# Phase 35 设计：ASIO 音频输出模式支持（Core + WPF）

- 日期：2026-12-19
- 状态：已交付并验收（2026-12-19，详见 [Phase 35 验收](../../PHASE35-ACCEPTANCE.md)）
- 代码基线：`master` / `b125ebe`（Phase 34 同规格采样级无缝播放已合入；默认 472 + 真实音频 8 = 480 测；`D-player.WinUI` 壳继续冻结）
- 规格尺度：完整特性项目（Project）
- 关联：[Phase 34 验收](../../PHASE34-ACCEPTANCE.md) · [Phase 32 验收](../../PHASE32-ACCEPTANCE.md) · [架构耦合分析](../../COUPLING.md)

---

## 1. 背景与意图（Intent & Why）

截至 Phase 34，D-player 已具备 WASAPI 共享模式、WASAPI 独占模式（高位深协商、静音门控暂停、离线防误外放）与同规格采样级无缝播放（[GaplessSampleProvider.cs](../../../D-player.Core/Services/GaplessSampleProvider.cs)）。在本地 Hi-Fi USB DAC 聆听场景中（以本机实装的 `Gustard USB Audio Device` 双声道 R2R 解码器为代表），ASIO 是绕过 Windows Core Audio 栈、直接与官方 USB Audio 驱动握手的另一条主力音频直通路径。

本机 64 位注册表（`HKLM:\SOFTWARE\ASIO`）实测存在四个已注册 ASIO 驱动：`Gustard USB Audio Device`（当前主力在用 R2R DAC）、`Topping USB Audio Device`（旧一体机遗留驱动，硬件已停用未连接）、`Realtek ASIO` 与 `DSDTranscoder`。核查 COM `InprocServer32` 注册表项可知，四个驱动的线程模型**全部为 `ThreadingModel=Apartment`（STA 单线程套间）**。与此同时，项目依赖已可同步升级至 `NAudio.Core 3.4.0`、`NAudio.Wasapi 3.4.0`、`NAudio.Asio 3.4.0` 与 `z440.atl.core 8.1.0`（四工程均零警告编译通过），可直接使用 `NAudio.Asio 3.4.0` 新引入的现代 `NAudio.Wave.AsioDevice`（内置 `Dispose` 实时回调排空同步，以及控制面板改缓冲触发 `DriverResetRequest` 后的 `Stop → Reinitialize → Start` 热恢复路径）。

阶段 35 旨在把 **ASIO 输出模式**无缝并入现有的三态音频输出体系，让用户能够在底栏一键菜单与设置弹窗中在 `WASAPI 共享模式 / WASAPI 独占模式 / ASIO 模式` 之间自由切换并保留各自独立的设备偏好，同时在同采样率专辑上继续享受 Phase 34 的不断流无缝直通，并在设置弹窗中提供随时调起驱动原生 ASIO 控制面板的入口。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）

- **输出模式三态扩展**：将 [AudioOutputMode.cs](../../../D-player.Core/Models/AudioOutputMode.cs) 扩展为 `WasapiShared`（WASAPI 共享模式）、`WasapiExclusive`（WASAPI 独占模式）与 `Asio`（ASIO 模式），全链路（设置持久化、底栏快捷菜单、设置弹窗、信息栏采样率徽标）保持一致。
- **双声道 Hi-Fi DAC 原生采样率 PCM 直通**：锁定曲目原生采样率直通 ASIO 驱动，绝不做软件重采样；立体声（`2 ch`）路由物理输出通道 `[0, 1]`，单声道（`1 ch`）在双声道及以上驱动上通过 `MonoToStereoSampleProvider` 自动镜像至 `[0, 1]`（仅暴露单输出通道的驱动上 `1 ch` 直通 `[0]`、`2 ch` 明确报错），`> 2 ch` 多声道音频明确报 `AudioOutputUnavailableException` 不静默截断。
- **专属惰性常驻 STA 消息泵宿主（`AsioStaThreadHost`）**：仅在首次触发 ASIO 打开、播放或控制面板操作时惰性启动 1 条后台 STA 线程（全程仅用 WASAPI 时 0 额外线程开销），内置 Win32 消息循环（`GetMessageW` / `TranslateMessage` / `DispatchMessageW`）与自定义 `SynchronizationContext`，串行托管 `AsioDevice` 全生命周期与 `Stopped` / `DriverResetRequest` 回调，既严格遵守 `Apartment` COM 契约，又绝不阻塞 WPF 主界面线程。
- **双轨设备偏好独立记忆**：在 [AppSettings.cs](../../../D-player.Core/Configuration/AppSettings.cs) 新增独立字段 `PreferredAsioDriver`（`string?`），与 WASAPI 的 `PreferredDeviceId` / `PreferredDeviceName` 互不覆盖，在 WASAPI 与 ASIO 之间来回切换无需重选设备。
- **严格防误外放与首次多驱动保护**：ASIO 体系无“系统默认驱动”概念；首次切入 ASIO 且 `PreferredAsioDriver == null` 时，仅当整机恰好只有 1 个已安装 64 位 ASIO 驱动才自动选中，若存在 0 个或 ≥ 2 个驱动则绝不盲选排序第一的驱动（避免误开 `DSDTranscoder`）；当所选驱动未连接/断电（如旧 `Topping USB Audio Device` 返回 `ASE_NotPresent` 或输出通道为 0）、驱动已卸载、采样率不支持或尚未选择驱动时，统一抛出携带明确中文诊断文案的 `AudioOutputUnavailableException` 走既有 `OutputDeviceError` → `ConfirmDialog("音频输出", ...)`，绝不静默回退到系统默认扬声器。
- **软件静音门控暂停与无缝衔接**：复用内部静音门控 `ExclusiveSilenceGateWaveProvider`，暂停时不断流输出全零静音帧以锁住 Gustard R2R DAC 硬件时钟（零继电器咔哒声、毫秒级恢复），曲尾保留 1 块静音排空帧；同采样率连续曲目与 Phase 34 `GaplessSampleProvider` 天然衔接，整张专辑仅打开一次 `AsioDevice`。
- **WPF 交互闭环与控制面板入口**：
  - 底栏 [PlayerBar.xaml.cs](../../../Views/Controls/PlayerBar.xaml.cs) 一键菜单支持三模式切换，下半区按当前模式动态显示 WASAPI 设备列表或已安装 ASIO 驱动列表（保留已选但已卸载驱动的 `（未安装）` 项）；
  - [SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml) 音频输出卡片支持三模式与双轨草稿联动（切模式不丢失另一模式草稿，取消不写盘不切流），并在选中 `ASIO 模式` 时显示右对齐 **「打开 ASIO 控制面板」** 按钮（切回 WASAPI 模式时自动折叠隐藏）；
  - 右侧曲目信息栏采样率在 ASIO 模式下显示为 `{SampleRate:N0} Hz · ASIO`（与独占模式的 `· 独占` 呼应）。

### 2.2 非目标（Non-Goals）

- **不做 DSD Native / DoP 比特流透传**：保持现有 PCM 浮点管线（`GaplessSampleProvider → EqualizerSampleProvider → SampleAggregator → VolumeSampleProvider`）。
- **不做非标准 ASIO 原生容器格式的手写 COM 互操作**：沿用 `NAudio.Asio 3.4.0` `AsioDevice.InitPlayback` 原生支持的四种 x86/x64 主流小端格式（`Int16LSB`、`Int24LSB`、`Int32LSB`、`Float32LSB`，覆盖 Gustard / Topping 等 Windows Thesycon USB Audio 2.0 驱动常用的 `Int32LSB`）；对于 `Int32LSB24`、`*MSB`、`DSD*` 等非标准原生编码，不绕过 `NAudio.Asio` 手写 unsafe COM 虚表，而是明确翻译为中文 `AudioOutputUnavailableException` 提示不支持。
- **不做多声道专业声卡自定义起始通道偏移**：`OutputChannels` 固定从物理通道 `0` 起始（专注双声道 Hi-Fi DAC），不暴露 `ChannelOffset` 配置项。
- **不做跨采样率软件重采样**：曲目采样率不被当前 ASIO 驱动支持时直接报错提示，严守原生采样率直通原则。
- **不动 `D-player.WinUI` 冻结壳**：`D-player.WinUI` 维持 0 文件改动，仅须持续通过门禁 3 零警告编译。

### 2.3 反目标（Anti-Goals）

- **绝不在 MTA 线程池（`Task.Run`）直接创建/释放 `AsioDevice` 或调用 `ShowControlPanel()`**：避免违反 `ThreadingModel=Apartment` COM 契约导致死锁、面板无消息泵或原生崩溃。
- **绝不借用 WPF 主 UI 线程同步承载 ASIO COM 驱动**：避免 USB DAC 切时钟、握手或拔线超时阻塞主窗口消息循环造成 UI 卡顿与异步关闭死锁。
- **绝不把任何 WPF / WinForms 类型引入 `D-player.Core`**：`AsioStaThreadHost` 的 Win32 消息循环仅通过最小 `user32.dll` P/Invoke 实现，`D-player.Core` 保持 100% WPF-free。
- **绝不破坏既有 WASAPI 共享/独占行为与单向依赖拓扑**：不修改 [WasapiAudioOutputFactory.cs](../../../D-player.Core/Services/WasapiAudioOutputFactory.cs) 的 WASAPI 核心逻辑，不让 `IPlaybackService` 膨胀，不引入循环依赖或未消费 DI 接口。

---

## 3. 工程约束

- **依赖包归口与 WinUI 冻结红线**：
  - [D-player.Core.csproj](../../../D-player.Core/D-player.Core.csproj) 统一维护 `NAudio.Core 3.4.0`、`NAudio.Wasapi 3.4.0`、`NAudio.Asio 3.4.0` 与 `z440.atl.core 8.1.0`；
  - [D-player.WinUI.csproj](../../../D-player.WinUI/D-player.WinUI.csproj)、[D-player.csproj](../../../D-player.csproj) 与 [D-player.Tests.csproj](../../../Tests/D-player.Tests.csproj) 均通过 `ProjectReference` 自动传递继承 `NAudio.Asio`，实现阶段将移除包管理器附带写入这三份工程文件的冗余直接 `NAudio.Asio` `PackageReference`，保证分支最终 diff 中 `D-player.WinUI` 严格为 **0 文件改动**。
- **耦合与质量红线**：
  - `D-player.Core` 100% WPF-free（静态扫描 0 命中）；全仓 0 `#pragma warning disable` / `NoWarn`；
  - `tools/coupling-audit/Invoke-CouplingAudit.ps1`：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`（零新增）、`M6 = none`（不新增任何未消费或新注册的 `I*` DI 接口）；
  - `M5 files >600 LOC`：所有新增文件与既有 `< 600 LOC` 文件严格保持 `< 600 LOC`（仅保留既有 4 个历史观察文件）。
- **既有契约保持**：
  - `NAudioPlaybackService` 核心播放链、无输出待命（`attachOutput: false`）、`SwitchOutputAsync` 热切与 Phase 34 无缝预装载逻辑继续通过统一 `IAudioOutputFactory → IWavePlayer` 契约工作，无需感知底层是 WASAPI 还是 ASIO；
  - 现有 480 条测试（含 WASAPI 共享/独占单测与真实音频测试）须全部通过且零回归。

---

## 4. 候选方案与取舍（Approaches）

| 方案 | 核心架构 | 取舍与结论 |
|---|---|---|
| **方案一（选定）** | **输出工厂路由分发 + `AsioDevice` (3.4.0) 专属惰性 STA 消息泵宿主 (`AsioStaThreadHost`)**：`IPlaybackService` 保持 25 成员零膨胀；`RoutingAudioOutputFactory` 按 `OutputMode` 分发，WASAPI 共享/独占原样委托现有 `WasapiAudioOutputFactory`，ASIO 走 `AsioManagedWavePlayer` + 单条惰性常驻后台 STA 消息泵线程；线程内串行托管 `AsioDevice` 生命周期、`DriverResetRequest` 热重置与控制面板会话复用。 | **采纳**：100% 满足 `Apartment` COM 与 Win32 消息循环契约；驱动握手与面板操作绝不卡顿 WPF 主界面；对既有 WASAPI 链路零侵入；不用 ASIO 时 0 额外线程开销。代价仅为新增约 220 行内部 STA 宿主封装类。 |
| 方案二（弃用） | **借用 WPF 主 UI 线程充当 ASIO 的 STA 宿主**：通过主线程 `SynchronizationContext` 把 `AsioDevice` 的打开、播放、释放和控制面板封送回 WPF UI 线程执行。 | 弃用：USB DAC 切采样率、拔线超时或驱动握手常同步阻塞 100–500 ms 以上，会直接拖慢 UI 渲染，且在 `SwitchOutputAsync` / 应用退出排空时存在 UI 同步等待死锁风险。 |
| 方案三（排除） | **直接在现有 `Task.Run`（MTA 线程池）裸调传统 `AsioOut`** | 排除：违反本机四个 ASIO 驱动 `ThreadingModel=Apartment` 契约，无稳定消息泵支撑驱动控制面板与隐藏窗口消息，线程池回收线程后易引发挂死或原生访问冲突。 |

---

## 5. 已确认的交互决策（User-Decided）

- 阶段 35 目标确定为 **ASIO 音频输出模式支持**，技术架构按 **方案一** 推进；
- 聚焦双声道 Hi-Fi DAC 聆听场景（以主力设备 `Gustard USB Audio Device` R2R 解码器为核心，不做多声道起始通道偏移）；
- 在 [SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml) 中提供 **「打开 ASIO 控制面板」** 入口（仅选中 ASIO 模式时显示）；
- 妥善兼容已停用但仍驻留在注册表中的旧驱动（如 `Topping USB Audio Device`）：选到未连接/断电驱动时明确中文弹窗提示硬件未就绪、绝不静默外放；
- 认可双轨设备偏好独立记忆、首次切入 ASIO 多驱动不盲选、软件静音门控暂停及 `· ASIO` 采样率徽标方案；
- 依赖同步使用已安装的 `NAudio.Asio 3.4.0`（配套 `NAudio.Core / Wasapi 3.4.0` 与 `z440.atl.core 8.1.0`），并统一归口到 [D-player.Core.csproj](../../../D-player.Core/D-player.Core.csproj)。

---

## 6. 默认工程细节（Builder Calls）

以下工程细节由架构侧预先拍板，供实现计划直接落地（如审阅时有不同偏好可直接提出调整）：

### 6.1 模型与持久化配置（`AudioOutputMode.cs` & `AppSettings.cs`）

- [AudioOutputMode.cs](../../../D-player.Core/Models/AudioOutputMode.cs)：
  - 枚举追加 `Asio = 2`；
  - `AudioOutputModes` 增加 `public const string AsioValue = "Asio";`；
  - `ParseOrDefault(string? value)`：去除首尾空白后大小写不敏感匹配 `"WasapiExclusive"` → `WasapiExclusive`、`"Asio"` → `Asio`，其余/空值/非法值一律回落 `WasapiShared`；
  - `Normalize(AudioOutputMode mode)`：仅保留三种合法枚举值，其余回落 `WasapiShared`；
  - `ToSettingValue(this AudioOutputMode mode)`：精确映射到 `"WasapiShared"` / `"WasapiExclusive"` / `"Asio"`。
- [AppSettings.cs](../../../D-player.Core/Configuration/AppSettings.cs)：
  - 新增 `public string? PreferredAsioDriver { get; init; }`（默认 `null`），独立保存用户上次选定的 ASIO 驱动名称；
  - 原 `PreferredDeviceId` / `PreferredDeviceName` 语义严格保持为 WASAPI 渲染终端偏好；`DPlayerJsonContext` 自动源生成新属性，既有老版 `settings.json` 缺失该键时安全反序列化为 `null`。

### 6.2 可测试 ASIO 后端抽象与惰性 STA 消息泵宿主（新建 `D-player.Core/Services/AsioStaThreadHost.cs`，`internal sealed`，`< 250 LOC`）

- **内部可测试后端抽象**（同文件或配套 `internal` 接口，不暴露公共 DI 接口）：
  - `internal interface IAsioBackend`：`IReadOnlyList<string> GetDriverNames()`、`IAsioSession OpenSession(string driverName)`；
  - `internal interface IAsioSession : IDisposable`：暴露 `string DriverName`、`int OutputChannelCount`、`AsioDeviceState State`、`bool IsSampleRateSupported(int sampleRate)`、`void ShowControlPanel()`、`void InitPlayback(IWaveProvider source, int[] outputChannels, bool autoStopOnEndOfStream)`、`void Start()`、`void Stop()`、`void Reinitialize()`、以及 `event EventHandler<StoppedEventArgs>? Stopped` 和 `event EventHandler? DriverResetRequest`；
  - 生产默认实现 `NAudioAsioBackend` / `NAudioAsioSession` 薄封装 `NAudio.Wave.AsioDevice`（`AsioDevice.GetDriverNames()`、`AsioDevice.Open(driverName)`、`AsioDevice.InitPlayback(new AsioPlaybackOptions { ... })` 等），单元测试可注入纯内存 Fake，无需真实 ASIO 硬件即可确定性覆盖全部状态机与异常分支。
- **DI 生命周期与零预热开销**：
  - 在 [ServiceCollectionExtensions.cs](../../../D-player.Core/Extensions/ServiceCollectionExtensions.cs) 中以具体类型注册 `services.AddSingleton<AsioStaThreadHost>()`（不新增 `I*` 接口，耦合审计 `M6` 保持 `none`；WPF 退出时 `App.OnExit` 调 `ServiceProvider.Dispose()` 自动触发其 `Dispose()`）。
  - 构造期**零线程启动、零注册表/COM/硬件调用**；仅当首次调用 `Invoke` / `InvokeAsync`（即用户真实启用 ASIO 播放或点击打开 ASIO 控制面板）时，在锁内惰性创建并启动唯一后台线程：`Name = "DPlayer.AsioSta"`、`IsBackground = true`、`SetApartmentState(ApartmentState.STA)`（保证即使在 WinUI 冻结壳未同步 `Dispose` 容器的场景下，`IsBackground = true` 也不会阻滞进程退出）。
- **纯 Win32 `HWND_MESSAGE` 隐藏消息窗 + 自定义 `SynchronizationContext`（100% WPF-free）**：
  - STA 线程启动后通过最小 `user32.dll` / `kernel32.dll` P/Invoke 注册自定义窗口类并创建一个隐藏的 **message-only window**（`CreateWindowExW(..., parent: HWND_MESSAGE, ...)`，窗口过程 `WndProc` 处理自定义消息 `WmInvoke = WM_APP + 1`），同时安装自定义 `AsioStaSynchronizationContext`（`Post` 将待执行项入 `ConcurrentQueue` 并调用 **`PostMessageW(_messageHwnd, WmInvoke, 0, 0)`** 唤醒）；
  - 刻意**不使用** `PostThreadMessageW`（`hwnd == NULL`）：在 Windows 中，只要驱动在 STA 线程上进入任意模态消息循环（如模态 `DialogBox` 控制面板、拖动非模态窗口标题栏或展开下拉框），系统模态循环会静默丢弃 `hwnd == NULL` 的线程消息；改用 `HWND_MESSAGE` + `PostMessageW` 后，即便处于嵌套模态循环内，窗口过程也能 100% 收到 `WmInvoke` 与 `DriverResetRequest` 回调，永不丢消息、永不卡死；
  - 随后进入标准 `GetMessageW` 主循环：收到窗口消息时执行 `TranslateMessage` + `DispatchMessageW`，`WndProc` 在收到 `WmInvoke` 时排空委托队列（并支持在嵌套模态循环内安全重入处理队列项），驱动控制面板 HWND 与隐藏计时器消息亦正常泵送；
  - 若调用方已在当前 STA 线程内部（重入调用 `Invoke` / `InvokeAsync`），直接同步内联执行，杜绝自死锁；
  - `Dispose()` 幂等：向 STA 线程投递收尾清理（销毁可能残留的 `_idlePanelSession`、`DestroyWindow(_messageHwnd)` 并调用 `PostQuitMessage(0)` 退出 `GetMessageW` 循环），在非本线程上有限等待 `Join(TimeSpan.FromSeconds(2))`。
- **控制面板与活跃播放会话协同及模态重入保护（`OpenControlPanelAsync(string driverName)`）**：
  - 宿主在 STA 线程上跟踪至多 1 个活跃播放会话 `_activeSession`、至多 1 个空闲控制面板会话 `_idlePanelSession`，以及重入深度计数器 `_controlPanelDepth` 与延迟释放队列 `_deferredDisposals`：
    1. 进入 `ShowControlPanel()` 前将 `_controlPanelDepth++`（并记录当前位于栈上的会话引用），在 `finally` 中 `_controlPanelDepth--`；当 `_controlPanelDepth` 归零时，立即排空执行 `_deferredDisposals` 中延后释放的会话 `Dispose()`；
    2. 若某驱动的 `ShowControlPanel()` 打开阻塞式模态 Win32 `DialogBox` 并在栈上运行内层消息循环：期间发生的 `DriverResetRequest`（重用同一 COM 实例执行 `Stop → Reinitialize → Start`）或流尾 `session.Stop()` 均可安全立即执行；若此时外部尝试对正在栈上的会话执行 `Dispose()`，宿主先同步执行 `session.Stop()` 立即停音，并将最终 `session.Dispose()`（`ReleaseDriver`）排入 `_deferredDisposals`，待最外层 `ShowControlPanel()` 出栈瞬间再释放 COM 实例——彻底杜绝 native C++ `this` 悬空崩溃与调用方死锁；
    3. 若 `_activeSession` 非空、未释放且 `string.Equals(_activeSession.DriverName, driverName, StringComparison.OrdinalIgnoreCase)`：直接在 `_activeSession` 上调用 `ShowControlPanel()`（避免单实例 ASIO 驱动重复 `Open` 报错；用户在面板改动缓冲大小时，驱动发出的 `kAsioResetRequest` 直接走 `_activeSession.DriverResetRequest` 自动热恢复）；
    4. 否则（当前在 WASAPI 模式、已停止、或在设置草稿里预览另一驱动）：若已存在不同驱动的 `_idlePanelSession` 则先释放；复用同驱动 `_idlePanelSession` 或通过 `backend.OpenSession(driverName)` 新建并调用 `ShowControlPanel()`，且**不立即 `Dispose`**（避免部分驱动采用进程内非模态 Win32 窗口时刚打开即被销毁）；待后续任意新播放会话创建前（`ReleaseIdlePanelSessionOnSta()`）、切换打开另一驱动面板时或 `AsioStaThreadHost.Dispose()` 时再于 STA 线程确定性释放；
    5. 若打开或唤起面板失败（驱动未安装、硬件未通电/未连接等），统一翻译为中文 `AudioOutputUnavailableException` 向上抛出，供设置弹窗经 `ConfirmDialog.ShowError` 提示。

### 6.3 ASIO 托管播放器（新建 `D-player.Core/Services/AsioManagedWavePlayer.cs`，`internal sealed : IWavePlayer`，`< 300 LOC`）

- **全操作 STA 封送**：构造期只记录驱动名与宿主引用（不触碰硬件），所有 `OpenSession`、`InitPlayback`、`Start`、`Stop`、`Reinitialize`、`Dispose` 全部经 `AsioStaThreadHost.Invoke` 串行执行。
- **`Init(IWaveProvider waveProvider)` 顺序校验与适配**：
  1. 先通知宿主释放可能残留的 `_idlePanelSession`，再在 STA 线程执行 `OpenSession(_driverName)` 并登记为 `_activeSession`；
  2. **硬件就绪/通道数检查优先于采样率检查**：若 `session.OutputChannelCount <= 0`（Thesycon 等 USB ASIO 驱动在 DAC 拔线/断电时的常见表现），直接抛 `AudioOutputUnavailableException` 提示「硬件未连接或未开启电源」，避免误报为“不支持 44,100 Hz 采样率”；
  3. **双声道聚焦与声道适配**：
     - 音源 `2 ch`：要求 `OutputChannelCount >= 2`，路由 `[0, 1]`；若驱动仅 1 通道则抛不支持立体声的 `AudioOutputUnavailableException`；
     - 音源 `1 ch`：若 `OutputChannelCount >= 2`，经 `MonoToStereoSampleProvider` 镜像为 2 声道并路由 `[0, 1]`（确保左右两声道同步出声）；若 `OutputChannelCount == 1`，路由 `[0]`；
     - 音源 `> 2 ch`：抛 `AudioOutputUnavailableException`（文案含 `{sampleRate:N0} Hz / {channels} 声道`，明确提示 ASIO 模式仅支持单声道或立体声双声道输出，建议切回 WASAPI 共享模式）；
  4. **原生采样率校验**：调用 `session.IsSampleRateSupported(sampleRate)`，不支持则抛 `AudioOutputUnavailableException`（含 `{sampleRate:N0} Hz`，提示检查解码器连接或切换输出模式）；
  5. **静音门控与 STA 串行曲尾停机封装（规避 `NAudio.Asio 3.4.0` MTA 线程池停机竞态）**：
     - 核查 `NAudio.Asio 3.4.0` `AsioDevice` 实现可知：启用 `autoStopOnEndOfStream: true` 时（或回调内抛出未捕获异常时），`AsioDevice` 会经 `ThreadPool.QueueUserWorkItem` 在 MTA 线程池线程上调用 `StopInternal` → `driver.Stop()`，且在释放 `stateLock` 后无锁执行 `IASIO::stop()`，与 `DPlayer.AsioSta` 上的 `Dispose()` 存在跨套间与原生 UAF 竞态风险；
     - 因此本实现固定传 **`autoStopOnEndOfStream: false`**，并在 [ExclusiveWaveFormatNegotiator.cs](../../../D-player.Core/Services/ExclusiveWaveFormatNegotiator.cs) 既有的 `ExclusiveSilenceGateWaveProvider` 外层包裹一个轻量内部 `AsioStreamWaveProvider`（置于 `AsioManagedWavePlayer.cs` 内，稳态零分配）：
       - 正常读取阶段直接透传样本；
       - 当 `ExclusiveSilenceGateWaveProvider.Read` 返回 `0`（此时其 1 块曲尾静音排空缓冲已输出完毕，确认到达真实 EOF）或上游读取抛出任意异常 `ex` 时，`AsioStreamWaveProvider` 将当前缓冲清零并返回 `buffer.Length`（确保 `AsioDevice` 音频回调绝不触发内部 `ThreadPool.QueueUserWorkItem(StopInternal)`），同时用原子单次门闩 `Interlocked.CompareExchange(ref _stopSignaled, 1, 0) == 0` 触发一次回调，向 `AsioStaThreadHost` 投递 `HandleStreamStopOnSta(Exception? error)`；
       - `HandleStreamStopOnSta` 严格在 `DPlayer.AsioSta` 上校验会话仍为当前活跃会话且未释放/未重置，随后在 STA 线程串行执行 `session.Stop()` 并按统一口径向外部触发 `PlaybackStopped`（若携带错误则翻译为 `AudioOutputUnavailableException`），100% 保证所有 `IASIO::stop()` 与 `ReleaseDriver()` 严守单线程 STA 串行不变量。
- **播放 / 静音门控暂停 / 停止 / 释放语义**：
  - `Play()`：复位 `_isGatedPause = false`、`_silenceGate.IsPaused = false` / `ResetEndOfStream()` 与 `_streamProvider.ResetStopSignal()`；在 STA 线程上若 `session.State != AsioDeviceState.Running` 则调用 `session.Start()`；
  - `Pause()`：当底层会话处于 `Running` 且未处于重置中时，仅设置 `_silenceGate.IsPaused = true` 与 `_isGatedPause = true`（`PlaybackState` 对外返回 `PlaybackState.Paused`），不停止 `AsioDevice`（锁死外置 R2R DAC 硬件时钟，消除停机咔哒声，恢复瞬间出声）；
  - `Stop()`：清除 `_isGatedPause`，在 STA 线程调用 `session.Stop()` 并重置静音门控与停止门闩；
  - `Dispose()`：`Interlocked.Exchange` 保证幂等，在 STA 线程解绑 `Stopped` / `DriverResetRequest`、注销宿主 `_activeSession` 并调用宿主安全释放（若当前会话正处于模态 `ShowControlPanel()` 栈上，先同步 `session.Stop()` 并把 `session.Dispose()` 排入 `_deferredDisposals`）；若 `Init` 中途任意步骤抛异常，`finally` 立即清理半初始化的 `IAsioSession` 防泄漏。
- **`DriverResetRequest` 热恢复与异常翻译**：
  - 订阅 `session.DriverResetRequest`（因 `AsioDevice` 捕获了 `AsioStaSynchronizationContext`，回调通过 `HWND_MESSAGE` 落在 STA 线程上）：
    - 若已释放或未完成 `Init`，忽略；
    - 置 `_isResetting = true`（期间屏蔽中间 `Stopped` 事件向 `NAudioPlaybackService` 冒泡，防止误判曲尾或设备断开）；
    - 记录 `bool wasRunning = session.State == AsioDeviceState.Running;` 与当前 `wasPaused = _isGatedPause;`；
    - 依次执行 `if (wasRunning) session.Stop(); session.Reinitialize(); if (wasRunning) session.Start();` 并保持原 `_silenceGate.IsPaused = wasPaused`；
    - 若重置过程中抛异常（例如用户在面板开启时直接拔掉 USB 线），清除 `_isResetting` / `_isGatedPause`，并将翻译后的 `AudioOutputUnavailableException` 通过外部 `PlaybackStopped` 通知上层暂停与弹窗。
  - **中文错误诊断翻译**：将 `AsioException`（`ASE_NotPresent`、`ASE_NoClock`、`ASE_HWMalfunction`、`ASE_InvalidMode` 等）、`COMException`、`ArgumentException`、`InvalidOperationException`、`NotSupportedException` 统一翻译为带驱动名的中文 `AudioOutputUnavailableException`（覆盖「未安装」「硬件未连接/未通电」「设备被占用或驱动模式异常」「不支持当前采样率/声道」「不支持该驱动的原生采样编码格式」五类核心场景）。

### 6.4 设备管理器扩展与路由输出工厂（`IAudioDeviceManager.cs`、`WasapiAudioDeviceManager.cs`、`RoutingAudioOutputFactory.cs`）

- [IAudioDeviceManager.cs](../../../D-player.Core/Services/IAudioDeviceManager.cs) 新增 4 个成员（均聚焦于同一“输出设备与模式偏好管理”职责）：
  - `IReadOnlyList<string> EnumerateAsioDrivers();`（异常安全，无驱动或注册表异常时返回空集合；剔除空白项、大小写不敏感去重并按 `StringComparer.CurrentCultureIgnoreCase` 排序）
  - `string? SelectedAsioDriver { get; }`
  - `void SelectAsioDriver(string? driverName);`（`Trim` 后空白归一为 `null`，变化时触发既有 `SelectedDeviceChanged`）
  - `Task OpenAsioControlPanelAsync(string driverName);`
- [WasapiAudioDeviceManager.cs](../../../D-player.Core/Services/WasapiAudioDeviceManager.cs)（预计 ~270 LOC `< 600`）：
  - 完整保留既有无参构造与 `internal WasapiAudioDeviceManager(IAudioEndpointProbe probe)` 重载（既有单测零破坏），增加 `[ActivatorUtilitiesConstructor]` 重载注入 `AsioStaThreadHost`（以及供单测使用的 `internal` 重载注入 `IAsioBackend`）；
  - 锁内新增 `_selectedAsioDriver`，与 `_selectedDeviceId` / `_selectedDeviceName` 完全正交，修改任意一方互不影响另一方。
- 新建 `D-player.Core/Services/RoutingAudioOutputFactory.cs`（`public sealed : IAudioOutputFactory`，`< 130 LOC`）：
  - 在 [ServiceCollectionExtensions.cs](../../../D-player.Core/Extensions/ServiceCollectionExtensions.cs) 中作为 `IAudioOutputFactory` 的 Transient 实现注册，取代直接注册 `WasapiAudioOutputFactory`（同时更新 [AddDPlayerCoreTests.cs](../../../Tests/Extensions/AddDPlayerCoreTests.cs) 对应类型断言）；
  - `WasapiAudioOutputFactory.cs`（457 LOC）本身**零侵入保留**，内部由 `RoutingAudioOutputFactory` 组合复用，既有全部 `WasapiAudioOutputFactoryTests` 原样全绿；
  - `CreateOutput()` 分发逻辑：
    - `AudioOutputMode.WasapiShared` / `AudioOutputMode.WasapiExclusive` → 直接返回 `_wasapiFactory.CreateOutput()`；
    - `AudioOutputMode.Asio` → 读取 `_deviceManager.SelectedAsioDriver`：
      - 若为空：检查 `_deviceManager.EnumerateAsioDrivers()`，`Count == 0` 抛「系统未检测到已安装的 64 位 ASIO 驱动」提示，`Count > 0` 抛「尚未选择 ASIO 输出驱动，请在底部输出菜单或设置中选择」提示；
      - 若非空：校验当前已安装驱动列表是否包含该驱动名（`OrdinalIgnoreCase`），若已被卸载则直接抛「ASIO 驱动「{name}」未安装或已被卸载」的 `AudioOutputUnavailableException`；否则返回 `new AsioManagedWavePlayer(matchedInstalledName, _asioHost)`。

### 6.5 `PlayerViewModel` 与 WPF 壳联动（`PlayerViewModel.cs`、`PlayerViewModel.Output.cs`、`PlayerBar.xaml.cs`、`SettingsDialog.xaml(.cs)`）

- [PlayerViewModel.cs](../../../D-player.Core/ViewModels/PlayerViewModel.cs) 与 [PlayerViewModel.Output.cs](../../../D-player.Core/ViewModels/PlayerViewModel.Output.cs)（分别 ~448 LOC / ~340 LOC，均 `< 600`）：
  - 新增 `[ObservableProperty]` `_selectedAsioDriver`（通知 `OutputDeviceToolTip`）与只读派生属性 `IsAsioMode => OutputMode == AudioOutputMode.Asio`；
  - `OutputMode` 变更同时通知 `IsExclusiveMode`、`IsAsioMode`、`HasCustomOutputSettings`、`OutputDeviceToolTip`、`SampleRateText`；
  - `HasCustomOutputSettings => HasCustomOutputDevice || IsExclusiveMode || IsAsioMode;`（底栏输出图标在自定义 WASAPI 设备、独占模式或 ASIO 模式下均以强调色高亮）；
  - `OutputDeviceToolTip`：
    - `WasapiShared`：`$"音频输出：{target}"`
    - `WasapiExclusive`：`$"音频输出：{target}（WASAPI 独占）"`
    - `Asio`：`$"音频输出：{SelectedAsioDriver ?? "未选择 ASIO 驱动"}（ASIO）"`
  - `SampleRateText`：
    - `WasapiExclusive`：`"{sr:N0} Hz · 独占"`
    - `Asio`：`"{sr:N0} Hz · ASIO"`
    - `WasapiShared`：`"{sr:N0} Hz"`
  - `InitializeOutputPreferences(AppSettings)` 同步加载 `PreferredDeviceId/Name`、`PreferredAsioDriver` 与 `OutputMode`（构造期仍零硬件调用）；`SyncSelectedDeviceFromManager()` 同步回写 `SelectedAsioDriver`；
  - 新增公开方法：
    - `IReadOnlyList<string> GetAvailableAsioDrivers()`；
    - `Task SelectAsioDriverAsync(string? driverName)`：与既有 `SelectOutputDeviceAsync` / `SelectOutputModeAsync` 共用 `_deviceSelectVersion` 代际守卫；更新内存与管理器并持久化 `PreferredAsioDriver`；若当前处于 `AudioOutputMode.Asio` 且驱动变更或 `_player.IsOutputUnavailable`，调用 `_player.SwitchOutputAsync()`；
    - `Task OpenAsioControlPanelAsync(string driverName)`：转发给 `_deviceManager.OpenAsioControlPanelAsync(driverName)`；
  - `SelectOutputModeAsync(AudioOutputMode mode)` 在切入 `AudioOutputMode.Asio` 且当前 `SelectedAsioDriver is null` 时：
    - 调用 `GetAvailableAsioDrivers()`：仅当 `Count == 1` 时自动选中 `drivers[0]` 并一次性持久化 `OutputMode = "Asio"` + `PreferredAsioDriver = drivers[0]`；
    - 当 `Count == 0` 时保持 `SelectedAsioDriver = null` 并调用 `_player.SwitchOutputAsync(attachOutput: true)`（若当前有曲目则即时提示未检测到 64 位 ASIO 驱动）；当 `Count >= 2` 时保持 `SelectedAsioDriver = null`（不盲选首项），仅持久化 `OutputMode = "Asio"` 并调用 `_player.SwitchOutputAsync(attachOutput: false)` 静默释放旧 WASAPI 输出、退回无输出待命态而不提前弹错，等用户随后在菜单/设置中选定驱动或直接按播放时再挂载/触发「尚未选择 ASIO 输出驱动」提示；
  - `ApplyDialogOutputDeviceAsync` 扩展可选末尾参数 `string? asioDriver = null`（配合 `bool hasAsioDriverUpdate = false` 区分显式清空 vs 旧签名调用）：先更新 WASAPI 设备偏好、ASIO 驱动偏好与 `OutputMode`，**仅当实际生效的输出目标真正变化**（模式变化，或新模式为 WASAPI 且 WASAPI 设备变了，或新模式为 ASIO 且 ASIO 驱动变了）时才触发一次 `_player.SwitchOutputAsync()`——**刻意不判断 `_player.IsOutputUnavailable`**，严格延续 Phase 32 契约：应用启动断点续播处于无输出待命态（`LoadAsync(track, attachOutput: false)`，此时 `IsOutputUnavailable == true`）时，用户在设置里仅修改音量、频谱或音乐库目录并点保存，绝不会提前抢占声卡或弹出音频输出报错框（同时保留底栏快捷菜单 `SelectOutputDeviceAsync` / `SelectAsioDriverAsync` / `SelectOutputModeAsync` 的 `|| _player.IsOutputUnavailable` 显式重试手势，以及仅改非活跃模式草稿时不中断当前播放）。
- [PlayerBar.xaml.cs](../../../Views/Controls/PlayerBar.xaml.cs)（~475 LOC `< 600`）：
  - 输出菜单顶部三项单选：`WASAPI 共享模式`、`WASAPI 独占模式`、`ASIO 模式`；
  - 分割线下按 `vm.IsAsioMode` 渲染：
    - `false`（WASAPI 共享/独占）：维持既有「系统默认输出」+ 在线 WASAPI 设备列表 + 离线 `（未连接）` 保留项；
    - `true`（ASIO 模式）：遍历 `vm.GetAvailableAsioDrivers()` 列出已安装 64 位 ASIO 驱动（当前选中项打勾）；若 `vm.SelectedAsioDriver` 非空且不在列表中，追加 `{SelectedAsioDriver}（未安装）`（打勾）；若整机无驱动且未选，显示禁用项 `未检测到已安装的 ASIO 驱动`。
- [SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml) 与 [SettingsDialog.xaml.cs](../../../Views/Dialogs/SettingsDialog.xaml.cs)（~250 LOC / ~400 LOC，均 `< 600`）：
  - `OutputModeOptions` 增加 `new(AudioOutputMode.Asio, "ASIO 模式")`，对应 `AsioModeHint = "ASIO 模式 · 绕过 Windows 音频栈按原生采样率直通驱动，需对应硬件已连接并开启电源"`；
  - 对话框内维护两份独立草稿：`_wasapiDraftSelection` 与 `_asioDraftDriver`（以及已枚举的 WASAPI 设备列表与 ASIO 驱动列表快照）：
    - 切换 `OutputModeComboBox` 时先回写当前下拉选中项到离开模式的草稿，再把 `OutputDeviceComboBox` 切换为目标模式的选项列表并恢复目标模式草稿；
    - ASIO 模式下 `OutputDeviceComboBox`：若驱动列表非空且 `_asioDraftDriver == null`，当 `Count == 1` 时默认选中唯一驱动，当 `Count >= 2` 时顶部提供 `请选择 ASIO 驱动…`（`Id = null`）占位项；若 `_asioDraftDriver` 不在已安装列表则保留 `{name}（未安装）` 项；若整机无 ASIO 驱动则显示单一禁用/占位提示项 `未检测到已安装的 ASIO 驱动`；
  - 在 `音频输出` 卡片中 `OutputModeComboBox` 下方增加右对齐按钮 `OpenAsioControlPanelButton`（文案 `打开 ASIO 控制面板`，沿用对话框现有按钮 `Padding="10,4"` 与 `Margin="0,10,0,0"`）：
    - 仅 `OutputMode == AudioOutputMode.Asio` 时 `Visibility = Visible`，其余模式 `Collapsed`；
    - 仅当当前选中的 ASIO 驱动为非空且已安装的驱动时 `IsEnabled = true`；
    - 点击后将 `_isOpeningControlPanel = true`，同步禁用 `OpenAsioControlPanelButton`、`SaveButton`、`CancelButton`、`OutputModeComboBox`、`OutputDeviceComboBox` 并在 `Closing` 事件中拦截窗口关闭（`e.Cancel = true`），异步调用 `_playerViewModel.OpenAsioControlPanelAsync(selectedDriver)`；失败时弹出 `ConfirmDialog.ShowError(this, "音频输出", ex.Message)`，`finally` 恢复全部控件与关闭能力（对外部独立进程型面板如 Thesycon 仅数毫秒即时返回，对阻塞式模态 `DialogBox` 面板则强制先关子面板再操作父设置窗，杜绝模态嵌套期间误触发切流或主线程同步停机死锁，且不修改任何已保存配置，取消对话框依然完全丢弃草稿）；
  - `Save_Click` 在一次 `_persistence.UpdateAsync` 内原子保存 `PreferredDeviceId`、`PreferredDeviceName`、`PreferredAsioDriver` 与 `OutputMode`，关窗后调用 `ApplyDialogOutputDeviceAsync` 按需单次热切。

---

## 7. 待留给实现计划的验证口径

1. **确定性单元测试（零硬件依赖、零 `Task.Delay`）**：
   - `AudioOutputModeTests`：`Asio` 枚举三态解析、大小写/空白归一化、未知值回落与 `AppSettings` 缺省字段反序列化往返；
   - `AsioStaThreadHostTests`：构造期零线程启动、首次调用惰性拉起且实测 `Thread.CurrentThread.GetApartmentState() == ApartmentState.STA` 与基于 `HWND_MESSAGE` 的自定义 `SynchronizationContext` 生效、重入调用不死锁、`OpenControlPanelAsync` 活跃会话复用 vs 空闲会话保留与新播前自动释放、阻塞式 `ShowControlPanel()` 栈上期间 `_controlPanelDepth` 延迟释放保护（`Stop` 立即生效、`Dispose` 待出栈后执行）、以及 `Dispose` 干净停机；
   - `AsioManagedWavePlayerTests`：双声道 `[0, 1]` 直通、单声道 `1 → 2` 镜像、`> 2 ch` 拒绝、`OutputChannelCount == 0` / `ASE_NotPresent` 翻译为硬件未连接中文异常、不支持采样率与不支持原生采样编码格式（`NotSupportedException` / `ArgumentException`）翻译、软件静音门控暂停不断流且 `PlaybackState == Paused`、`autoStopOnEndOfStream: false` 下 `AsioStreamWaveProvider` 在曲尾排空或上游读取抛异常时零填充缓冲并投递到 STA 线程串行 `Stop()` + 触发 `PlaybackStopped`、以及 `DriverResetRequest` 执行 `Stop → Reinitialize → Start` 期间不误报 `TrackEnded` 且重置失败时正确向外部上报异常；
   - `RoutingAudioOutputFactoryTests` & `WasapiAudioDeviceManagerTests`：三态分发（WASAPI 不触碰 ASIO 宿主、ASIO 缺省空驱动/0 驱动/已卸载驱动明确抛 `AudioOutputUnavailableException`）、WASAPI 与 ASIO 偏好正交独立、驱动枚举排序去重与异常降级；
   - `PlayerViewModelOutputTests`：三态 `OutputDeviceToolTip` / `SampleRateText` / `HasCustomOutputSettings`、`SelectOutputModeAsync(Asio)` 单驱动自动选中 vs 多驱动不盲选、`SelectAsioDriverAsync` 并发代际防竞态、以及 `ApplyDialogOutputDeviceAsync` 仅改非活跃模式草稿或启动无输出待命态（`IsOutputUnavailable == true`）保存无关设置时不触发冗余 `SwitchOutputAsync`；
   - `AddDPlayerCoreTests`：验证 `AsioStaThreadHost` 惰性零启动、`RoutingAudioOutputFactory` 解析与同步/异步容器 `Dispose` 无异常。
2. **真实音频硬件集成测试（`Category=AudioDevice`）**：
   - 验证本机 `AsioDevice.GetDriverNames()` 可安全枚举且包含预期已安装驱动；若本机主力在线 ASIO 驱动可用则验证基础开流/无缝流契约，若驱动对应硬件未通电则验证准确抛 `AudioOutputUnavailableException` 且零进程崩溃。
3. **全量门禁、耦合审计与实机 GUI 验收**：
   - `tools/verify-gates.ps1 -Full -Audio`（门禁 1/2/3 全部 0 警告 0 错误，含冻结的 `D-player.WinUI` 且 `D-player.WinUI` diff 为 0）；
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1`（`0 cycles`、`0 violations`、`IPlaybackService = 25 members`、`M6 = none`、无新增 `> 600 LOC` 文件）；
   - Core WPF-free 静态扫描（0 命中）与全仓警告抑制扫描（0 命中）；
   - Release 单文件发布验证（`dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true`）；
   - 实机 GUI 验收（严格先确认 `D-player` 进程数为 0，并对 `%LOCALAPPDATA%\D-player\` 三份 JSON 做 `try / finally` SHA-256 备份与逐字节还原）：验证底栏三模式菜单、设置弹窗双轨草稿切换与「打开 ASIO 控制面板」按钮可见性/行为、选择离线旧驱动（如 `Topping USB Audio Device`）时的中文报错弹窗与防误外放、以及切换主力 `Gustard USB Audio Device` 播放与 `· ASIO` 采样率显示。
