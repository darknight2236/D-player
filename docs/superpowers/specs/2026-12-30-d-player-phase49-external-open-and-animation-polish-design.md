# D-player Phase 49 设计文档：外部文件关联启动 / 单实例跨进程投递与全应用交互动画流畅度打磨

- **日期**：2026-12-30
- **阶段**：Phase 49（`v1.0.0` 发布前的最后一块桌面交互与动效收口阶段）
- **目标工程**：`D-player.Core`（`net11.0-windows`，100% WPF-free & WinRT-free）、`D-player` WPF 主壳（`net11.0-windows10.0.19041.0`）、`Tests`（`net11.0-windows`）
- **冻结边界**：`D-player.WinUI/` 严格 `0 diff`（仅门禁 3 编译通过，`0W / 0E`）

---

## 1. 背景与设计意图（Intent & Why）

在进入阶段 50 打包发布首个正式版 Release（`v1.0.0`）之前，D-player 的核心音频管线、曲库歌单与多形态伴听功能已全部闭环，但在桌面软件的**日常开箱体感**上还剩最后两块明显拼图：

1. **外部文件打开与单实例传参缺口**：
   - 目前 `App.OnStartup` 未消费 `StartupEventArgs.Args`，单实例守卫也仅通过无载荷 `RegisterWindowMessageW` 唤醒旧窗口；用户将音频、`.cue`、文件夹或 `.m3u8` 拖到 `D-player.exe` 图标上，或在 Windows 资源管理器中右键选择「打开方式 → D-player」时，冷启动不会自动起播，热运行则直接丢弃传入的文件路径。
   - `WindowsShellIdentity` 目前仅注册了 `AppUserModelId` 与开始菜单快捷方式，尚未在当前用户 `HKCU` 下登记受支持格式的 `OpenWithProgids`，导致资源管理器「打开方式」推荐列表中默认看不到 D-player。
2. **全应用交互与动画流畅度断层**：
   - **现有局部动画不够丝滑（4 个实测根因）**：
     1. WPF `Timeline` 默认锁死 `60 FPS`，在 `120Hz/144Hz/165Hz` 高刷显示器上与硬件光标帧率脱节；
     2. `PlayQueueDrawer.AnimateOpen` 与 `NowPlayingOverlayView.AnimateOpen` 在开启动画首帧同帧同步触发虚拟化列表容器刷新与背景计算，吃掉起手前两帧；`PlaylistView` 内联过滤框直接动画化 `FrameworkElement.Width`，引发逐帧工具栏 `Measure/Arrange` 重排，且收起过滤框时无收起动画直接瞬断；
     3. `LyricsSmoothScrollController.OnRendering` 在运动减速尾段逐帧强制 `Math.Round` 到整数物理像素，导致慢速收尾出现 1px 阶梯跳动；
     4. 复杂多层玻璃子树（如播放队列抽屉）滑动期间缺少「运动中开启、停稳立即卸载」的瞬态 `BitmapCache`，每帧重复提交整棵视觉树。
   - **高频主干路径仍为 `0ms` 生硬瞬切**：主内容区页面切换（歌单间切换、歌单 ↔ 音乐库、音乐库四级钻取进退）、全系模态玻璃弹窗与右键/下拉菜单弹出、设置/属性弹窗分段页签切换、右栏封面收折与切歌封面/氛围光切换、底栏核心播控按钮按压回弹均缺少过渡反馈。

本阶段将一次性补齐**方案 A 非污染外部打开闭环（含 `HKCU` `OpenWith` 注册与多进程并发聚合）**，并在 WPF 壳建立统一的 **`FluentMotion` 高刷合成动效引擎**，根治现有掉帧/阶梯感并补齐主干过渡动效。

---

## 2. 目标、非目标与反目标（Goals, Non-Goals & Anti-Goals）

### 2.1 目标（Goals）
1. **外部文件启动与单实例跨进程投递（方案 A）**：
   - 冷启动传参、拖放文件/文件夹到 `D-player.exe`、以及运行中单实例跨进程投递全部打通。
   - 针对 Windows 资源管理器多选文件「打开方式」连续拉起多个短命单参数进程的行为，内置 **`150ms` 突发聚合窗口（最大上限 `600ms`）**，合并为同一批次按序起播，绝不连切多次歌。
   - 音频文件（10 种格式）、外部 `.cue`（自动展开分轨）、文件夹（递归扫描 + `.cue` 整轨自动去重）统一走隐藏播放队列 `Playlists.PlayLibraryTracksAsync(tracks, 0, "外部打开")` 立即起播首曲，**100% 不篡改、不污染用户任何现有歌单**；`.m3u/.m3u8/.pls` 播放列表文件走导入新建普通歌单并自动起播首曲。
   - 遵循**默认窗口唤醒策略**：纯空参二次启动始终唤醒主窗口；打开外部音频/CUE/文件夹时，若当前处于**置顶迷你悬浮窗模式**，则保持迷你悬浮窗在桌面无缝切歌起播而不强弹大主窗；若未开迷你窗且主窗最小化/藏于托盘/位于后台，则自动唤醒主窗至前台（导入 `.m3u/.m3u8/.pls` 新建歌单时始终唤醒主窗展示新歌单）。
2. **非侵入式 `HKCU` `OpenWith` 注册表登记**：
   - 随 `WindowsShellIdentity.EnsureProcessAndShellRegistration()` 在 `HKCU\Software\Classes` 幂等登记 `DPlayer.Audio`、`DPlayer.Playlist`、`Applications\D-player.exe`（含 `SupportedTypes`）以及全部 14 种后缀（10 音频 + `.cue` + 3 播放列表）的 `OpenWithProgids`。
   - 仅当键值实际发生新建或路径变更时才调用一次 `SHChangeNotify(SHCNE_ASSOCCHANGED)`，日常启动零写盘、零桌面图标闪烁。
3. **统一 `FluentMotion` 动效层与全应用流畅度升级**：
   - 建立零环路叶子命名空间 `DPlayer.Views.Animation`，统一解锁 `120 FPS` 时间线帧率、尊重系统 `SystemParameters.ClientAreaAnimation` 无障碍开关、提供防重入代际令牌与「运动期挂瞬态 `BitmapCache` → 停稳立即卸载恢复 ClearType 文字锐度」能力。
   - 修复上述 4 处现有动画掉帧/阶梯感/缺收起动画问题。
   - 补齐 5 类高频过渡动效：主内容区与音乐库方向性切页、7 个模态玻璃弹窗与菜单/下拉浮层轻缩放浮现、设置/属性弹窗分段页签切换、右栏封面收折与切歌封面/氛围光交叉淡入、底栏/沉浸坞/迷你窗核心播控键轻弹性按压回弹。

### 2.2 非目标（Non-Goals）
- 不在应用内新增“抢占系统默认音乐播放器”设置面板，不读写受系统哈希保护的 `HKCU\...\FileExts\...\UserChoice`，也不申请管理员权限写 `HKLM`。
- 不引入任何第三方 NuGet 动效库或 IPC 库。
- 不做超过 `260ms` 的花哨长动画（如翻转、3D 旋转、弹簧过冲晃动或逐行瀑布流延迟加载列表项），确保大歌单与虚拟化网格切换零迟滞。

### 2.3 反目标（Anti-Goals）
- **严禁污染用户歌单**：外部双击试听单曲绝不能往用户上次查看的普通歌单末尾偷塞曲目，也不能报错拦截只读智能歌单/文件夹歌单。
- **严禁导致静态文字发虚**：任何 `ScaleTransform` / `TranslateTransform` / `BitmapCache` 在动画完成后必须彻底卸载（`CacheMode = null` 且 `BeginAnimation(..., null)` 落回精确整数基准值 `0` / `1.0`），绝不允许静止态界面出现 ClearType 失效或亚像素发糊。
- **严禁阻塞或吞掉高频点击**：所有切页与页签进场动画不得在进场期间禁用 `IsHitTestVisible`，连续快速点击侧栏或返回键时必须按最新代际令牌立即打断旧动画、直接响应最新状态。
- **严禁冷启动双开丢件或旧断点弹窗打断新外部播放**：当冷启动已携带有效外部待播参数时，不得弹出上一次会话遗留的“上次播放的文件已不存在”模态警告框挡住本次播放。

---

## 3. 硬性架构与文件水位约束（Constraints）

1. **工程与平台隔离**：
   - `D-player.Core` 与 `Tests` 维持 `net11.0-windows`，**零 WPF 引用、零 WinRT 引用**。
   - `D-player.WinUI/` 维持严格 **`0 diff`**，并通过 `verify-gates.ps1 -Full` 门禁 3（`0W / 0E`）。
2. **耦合审计红线（`Invoke-CouplingAudit.ps1`）**：
   - `M2 = 0 cycles`，`M3 = 0 violations`：
     - **特别注意 `M3`**：`DPlayer.Configuration` 严禁 `using DPlayer.Services*`（因此播放列表后缀集合必须下沉至 `DPlayer.Models.AudioConstants` 作为单一事实源，`DPlayer.Services.PlaylistFiles.PlaylistFileFormats` 委托引用它，`ShellIdentitySpec` 仅 `using DPlayer.Models`）。
     - **特别注意 `M2`**：新增 `DPlayer.Views.Animation` 必须保持纯叶子命名空间（仅允许 `using System.*` 与 `using DPlayer.Models`，**严禁** `using DPlayer.Views` / `DPlayer.Views.Controls` / `DPlayer.Views.Dialogs` / `DPlayer.Views.Theming`）；同理 `DPlayer.Views.Dialogs` 严禁引入 `DPlayer.Views` 或 `DPlayer.Views.Controls`（由 `TrackPropertiesDialogContractTests` 强制锁定）。
   - `M4` 六大核心接口宽度零膨胀：`IPlaybackService = 25`、`IPlaylistService = 2`、`ISettingsPersistence = 2`、`ITrackMetadataReader = 2`、`ILibraryScannerService = 3`、`ILibraryCache = 2`。
   - `M5` Core + WPF 单文件 `> 600 LOC = 0`；`M6 = none`；`DPlayerJsonContext` 不新增无关 IPC DTO 以保持 `JsonContractParityTests` 100% 稳定。
3. **既有契约单测文件行数与结构水位**：
   - `Views/MainWindow.xaml.cs`：**`<= 575 LOC`**（当前 `549 LOC`），保留 `MainWindow_PreviewKeyDown` → `MapKey` → `DispatchShortcut` → `OpenSettingsDialog` 连续切片顺序；新增逻辑拆分至 `Views/MainWindow.ExternalOpen.cs` 与 `Views/MainWindow.Motion.cs`。
   - `Views/Controls/PlayQueueDrawer.xaml.cs`：**`<= 588 LOC`**（当前 `588 LOC`）；将抽屉开合动画提取至 `Views/Controls/PlayQueueDrawer.Animation.cs`，使主文件降至 `~480 LOC`（同步将 `LocateEntrypointsContractTests` 中 `Assert.Equal(588, ...)` 演进为 `<= 588` 上限断言，与 `TrackInspectorPlayQueueContractTests` 对齐）。
   - `Views/Dialogs/TrackPropertiesDialog.xaml.cs`：**`<= 450 LOC`**（当前 `443 LOC`，由 `TrackPropertiesDialogContractTests` 锁定）；弹窗进场通过 XAML 附加属性挂载，页签切换动效放入 `Views/Dialogs/TrackPropertiesDialog.Motion.cs`（保持无 `DPlayer.Views(.Controls)` 引用）。
   - `Views/Controls/LibraryAlbumDetailView.xaml.cs`：**`<= 490 LOC`**（当前 `478 LOC`）。
   - `D-player.Core/ViewModels/PlaylistsViewModel.cs`（`588 LOC`，保持零改动，直接复用公开的 `PlayLibraryTracksAsync` 与 `ImportPlaylistFileAsync`）与 `D-player.Core/ViewModels/MainViewModel.cs`（`575 LOC`，外部启动门面放入 `MainViewModel.ExternalOpen.cs`）。
4. **视觉渲染铁律**：
   - 严禁使用 WPF `BlurEffect` 或 `DropShadowEffect`；严禁在非胶囊矩形容器上使用 `CornerRadiusPill`；所有动态色板画刷必须使用 `DynamicResource`（不在 `GradientStop.Color` 上绑 `DynamicResource`）。

---

## 4. 备选路线对比与选型结论（Approaches）

| 维度 | 路线一（已选定）：分桶 `NamedPipe` + Core `ExternalLaunchCoordinator` + 统一 `FluentMotion` | 路线二：Win32 `WM_COPYDATA` + 各视图分散补写局部 `Storyboard` | 路线三：引入第三方 WPF 动效包 + 独立关联管理子系统 |
|---|---|---|---|
| 冷/热启动单实例传参 | 抢到 `Mutex` 后立即起当前用户 `NamedPipe`，冷启动窗口未创建前亦可入队缓冲，零丢件 | 冷启动期主窗口 `HWND` 尚未创建，次级进程轮询 `FindWindow` 易超时丢件且有 UI 重入隐患 | 外部 IPC 包冗余重型 |
| 多选文件「打开方式」 | Core 层 `TimeProvider` 驱动 `150ms` 突发聚合窗口，N 个并发短进程自动合批连播且 100% 可单测 | 缺乏统一聚合协调器，易导致连续 5 次切歌重装音频链 | 与业务层耦合笨重 |
| 动画帧率与文字清晰度 | `FluentMotion` 统一解锁 `120 FPS`、统一瞬态 `BitmapCache` 生命周期与系统无障碍退让 | 分散手写易漏设帧率、漏卸载动画时钟或缓存，导致文字长期发糊 | 易与虚拟化面板、`AeroSheenOverlay` 及双主题 `DynamicResource` 冲突，违反零新包纪律 |

**结论**：采用**路线一**，并搭配用户确认的**迷你悬浮窗感知默认唤醒策略**。

---

## 5. 详细设计 —— Part A：外部文件关联启动与单实例跨进程投递

### 5.1 后缀单一事实源与单实例管道标识
1. **`D-player.Core/Models/AudioConstants.cs`**：
   - 新增播放列表后缀常量（顺序固定为公开契约）：
     ```csharp
     public static readonly IReadOnlyList<string> PlaylistExtensions = new[] { ".m3u", ".m3u8", ".pls" };
     ```
   - 新增 `public static bool IsPlaylistFile(string? path)`（空串或含 `|` 的虚拟路径返回 `false`，大小写不敏感匹配 `PlaylistExtensions`）；`PlaylistFileFormats.Extensions` 与 `PlaylistFileFormats.IsPlaylistFile` 改为直接委托/复用 `AudioConstants`（消除重复维护，且保留 `PlaylistFileFormats.IsPlaylistFile` 既有行为）。
   - 新增 `public static readonly IReadOnlyList<string> AllOpenWithExtensions`（按序汇总 `AudioExtensions` 10 项 + `CueExtension` 1 项 + `PlaylistExtensions` 3 项，共 14 项）。
2. **`D-player.Core/Configuration/DPlayerDataPaths.cs`**：
   - 保持既有 `GetSingleInstanceIdentifiers()` 返回元组 `(string MutexName, string ActivateMessageName)` 签名与长度契约不变。
   - 新增 `public string GetSingleInstancePipeName()`：复用同一规范化目录 SHA-256 前 8 字节大写十六进制哈希 `hex`，返回 `$"DPlayer.SingleInstance.Pipe.{hex}"`，保证 WPF 正式数据目录、WinUI 数据目录与并行测试临时目录彼此物理隔离。

### 5.2 单实例 `NamedPipe` 跨进程通道（`D-player.Core/Services/SingleInstanceIpcChannel.cs`）
- **零反射二进制帧协议（`SingleInstanceWireProtocol`）**：
  - 帧结构：`uint Magic = 0x44504C59` (`"DPLY"`)、`ushort Version = 1`、`int ArgCount` (`0..512`)，随后紧跟 `ArgCount` 个 UTF-8 字符串（每项 `int ByteLength` `0..32768` + 原始 UTF-8 字节）；整帧总字节上限 `262,144`（256 KB）。超限、魔数不符或截断流直接安全丢弃并返回 `false`，绝不抛未捕获异常。
  - 提供纯流读写静态方法 `TryWritePayloadAsync(Stream, IReadOnlyList<string>, CancellationToken)` / `TryReadPayloadAsync(Stream, CancellationToken)`，可在单测中直接用 `MemoryStream` 覆盖全部边界与畸形帧。
- **服务端（`SingleInstancePipeServer : IAsyncDisposable, IDisposable`）**：
  - 使用 `new NamedPipeServerStream(pipeName, PipeDirection.In, maxNumberOfServerInstances: NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly)`。`PipeOptions.CurrentUserOnly` 从操作系统内核级限制仅当前登录用户进程可连接。
  - 采用预挂接双监听槽策略：在 `WaitForConnectionAsync` 接住一个客户端后立即开启下一轮监听实例、并发读取当前连接（单连接读取超时 `1500ms`），确保资源管理器同时拉起 10~20 个进程时无一连接被拒绝或排队超时。
  - **早鸟缓冲队列**：在主窗口尚未调用 `AttachConsumer(Action<IReadOnlyList<string>> handler)` 之前，收到的所有有效参数包按到达顺序存入线程安全队列；一旦 `AttachConsumer` 注册，立即按 FIFO 顺序排空既有队列并将后续连接实时推给 `handler`。
- **客户端（`SingleInstancePipeClient`）**：
  - `public static bool TrySend(string pipeName, IReadOnlyList<string> args, int timeoutMs = 1200)`：使用 `NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly)` 连接并写入帧、调用 `Flush()`。
- **`App.xaml.cs` 启动与退出衔接**：
  - 当 `!createdNew`（已有主实例在运行）：先调用 `AllowSetForegroundWindow(AsfwAny)`，接着调用 `SingleInstancePipeClient.TrySend(pipeName, e.Args)`；若管道连接失败且 `e.Args.Length == 0`（极端兜底），仍发送原有的 `PostMessageW(HwndBroadcast, activateMsg, 0, 0)`，随后立即释放句柄并 `Shutdown()`。
  - 当 `createdNew == true`（当前为主实例）：**紧跟在 `_singleInstanceMutex` 创建成功之后第 1 步**即启动 `_ipcServer = new SingleInstancePipeServer(pipeName)`，如果当前冷启动 `e.Args.Length > 0`，同步将其作为首包压入启动缓冲；在 `OnExit` 中确定性 `Dispose()` `_ipcServer`。

### 5.3 外部输入分类展开与 `150ms` 突发聚合（`ExternalOpenModels.cs` & `ExternalLaunchCoordinator.cs`）
1. **纯函数分类与路径展开器 `D-player.Core/Models/ExternalOpenModels.cs`（及 `D-player.Core/Services/ExternalOpenPathResolver.cs`）**：
   - **参数清洗（`ExternalOpenArgumentNormalizer`）**：
     - 剥离首尾空白与成对包裹引号；跳过空字符串。
     - 若参数是合法 `file://` 本地 URI（`Uri.TryCreate(..., UriKind.Absolute, out var uri) && uri.IsFile`），转换为 `uri.LocalPath`。
     - 若参数以 `-` 或 `/` 开头且磁盘上既不是已存在文件也不是已存在目录（如 `--minimized` 等命令行开关），静默忽略。
     - 调用 `Path.GetFullPath` 规范化，按到达顺序以 `StringComparer.OrdinalIgnoreCase` 对原始顶层路径去重。
   - **文件系统解析与 `.cue` 展开（`ExternalOpenPathResolver`）**：
     - 对每个规范化路径按磁盘真实存在性分流（输出 `ExternalOpenResolvedBatch(IReadOnlyList<string> PlayableTrackKeys, IReadOnlyList<string> PlaylistFilePaths)`）：
       1. **实体音频文件**（`File.Exists(p) && AudioConstants.IsAudioFile(p)`）→ 加入待展开媒体组。
       2. **外部 `.cue` 文件**（`File.Exists(p) && AudioConstants.IsCueFile(p)`）→ 通过 `CueSheetCache.ExpandCueFileForManualInput(p)` 展开为 `<cuePath>|01..NN` 虚拟轨（若同批次同时框选了该 `.cue` 及其指向的整轨音频文件，利用 `CueDirectoryExpander` 同源整轨去重逻辑自动剔除被 `.cue` 覆盖的整轨大文件，避免整轨与分轨重复入队！）。
       3. **文件夹路径**（`Directory.Exists(p)`）→ 递归枚举受支持音频与 `.cue` 文件，按自然路径排序后经 `CueDirectoryExpander.Expand` 展开。
       4. **播放列表文件**（`File.Exists(p) && AudioConstants.IsPlaylistFile(p)`）→ 加入 `PlaylistFilePaths`。
       5. 不存在或不受支持后缀的文件静默跳过。
     - 最终对 `PlayableTrackKeys` 按 `TrackLocator.NormalizeUpperKey` 做保序去重。
2. **突发聚合与方案 A 执行协调器 `D-player.Core/ViewModels/ExternalLaunchCoordinator.cs` + `MainViewModel.ExternalOpen.cs`**：
   - `MainViewModel` 构造函数在末尾追加可选依赖 `ILibraryScannerService? scanner = null`（由现有 `AddDPlayerCore` 单例自动注入，`D-player.WinUI/` 零改动，既有测试调用 `new MainViewModel(...)` 零破坏）。
   - 基于注入的 `TimeProvider`（与 `MainViewModel` 现有 `clock` 同源，测试可直接复用 `ManualTimeProvider` 零等待推进）：
     - **`EmptyArgs` 立即唤醒**：若 `rawArgs.Count == 0` 且当前无待聚合文件批次，不等待 `150ms`，立即在 UI 上下文触发 `ExternalLaunchWakeAction.RestoreMainWindow`。
     - **`150ms` 滑动窗口 + `600ms` 封顶**：收到非空 `rawArgs` 时追加到当前批次缓冲；若主实例尚未完成 `MainViewModel.InitializeAsync()`，仅累积缓冲不启动计时器；主实例已水化后，每次追加重置 `150ms` 定时器，但距本轮批次首包到达满 `600ms` 时强制触发执行。
     - **冷启动与上次播放恢复的协同**：
       - `MainViewModel` 新增 `public bool HasPendingExternalOpenTargets`（检查启动期已注入的 `rawArgs` 是否能解析出至少 1 个有效媒体路径或播放列表文件）。
       - 在 `MainViewModel.InitializeAsync()` 中：若 `HasPendingExternalOpenTargets == true`，跳过 `RestoreLastPlayedAsync` 的旧曲音频链预加载与缺失文件警告文案（仅调用 `Playlists.RestoreActiveUpNextTrack(null)` 清理挂起状态），并在 `IsInitialized = true` 后立即消费该外部批次，实现冷启动直达新曲、零旧文件弹窗干扰；若冷启动传入的参数全部无效（`HasPendingExternalOpenTargets == false`），则照常执行原有的 `RestoreLastPlayedAsync` 断点恢复。
     - **批次落地执行（方案 A）**：
       1. 若 `batch.PlayableTrackKeys.Count > 0`：
          - 调用 `await _scanner.ReadMetadataBatchAsync(batch.PlayableTrackKeys)` 并行读取免封面元数据；
          - 若读出 `tracks.Count > 0`，调用 `await Playlists.PlayLibraryTracksAsync(tracks, startIndex: 0, contextName: "外部打开")`，立即起播首曲并保留完整待播列表于隐藏队列（侧栏与用户全部歌单 `100%` 零改动）。
       2. 若 `batch.PlaylistFilePaths.Count > 0`：
          - 逐个调用 `await Playlists.ImportPlaylistFileAsync(playlistPath)` 导入为新普通歌单并设为 `ViewedPlaylist`，同时切换 `IsLibraryViewActive = false`；
          - 若步骤 1 未起播任何音频/CUE 曲目，则自动对首个导入成功且非空的新歌单执行 `await Playlists.HandleDoubleClickPlay(firstImportedVm, 0)` 立即起播第 1 首。
       3. **窗口唤醒决策（`ExternalLaunchWakeAction`）**：
          - `RestoreMainWindow`：适用于空参二次启动，或本次成功导入了 `.m3u/.m3u8/.pls` 歌单，或本次成功起播了外部音频/CUE/文件夹且 `MiniPlayer.IsOpen == false`（`MainWindow.ExternalOpen.cs` 调用 `RestoreFromTray()` 将隐藏/最小化/后台的主窗唤醒至前台）。
          - `KeepMiniPlayer`：适用于本次仅起播外部音频/CUE/文件夹（无新导入 `.m3u8` 歌单）且 `MiniPlayer.IsOpen == true`——保持置顶迷你悬浮窗原位无缝切歌，不弹回大主窗。
          - `None`：非空参数全部无效/不存在（不误杀当前播放，也不弹窗刷屏）。

### 5.4 当前用户 `HKCU` 非侵入式 `OpenWith` 注册（`ShellIdentitySpec.cs` & `WindowsShellIdentity.cs`）
1. **`ShellIdentitySpec.cs`（纯函数规范层，100% 可单测）**：
   - 新增常量：
     - `public const string AudioProgId = "DPlayer.Audio";`
     - `public const string PlaylistProgId = "DPlayer.Playlist";`
     - `public const string AudioFriendlyTypeName = "D-player 音频文件";`
     - `public const string PlaylistFriendlyTypeName = "D-player 播放列表";`
   - 新增纯辅助方法：
     - `FormatOpenCommand(string exePath)` → `"\"<NormalizedExePath>\" \"%1\""`
     - `FormatDefaultIcon(string exePath)` → `"<NormalizedExePath>,0"`
     - `GetOpenWithProgId(string extension)` → `.m3u/.m3u8/.pls` 返回 `PlaylistProgId`，10 种音频与 `.cue` 返回 `AudioProgId`，其余返回 `null`。
2. **`WindowsShellIdentity.cs`（幂等注册表写入）**：
   - 在 `EnsureProcessAndShellRegistration()` 末尾（已通过 `IsRegistrationSkipped` 与 `IsRegisterableExecutable` 守卫后）调用 `EnsureOpenWithRegistration(exePath!)`，全程 `try/catch` 容错不阻塞启动：
     - 幂等核对并按需更新 `HKCU\Software\Classes\DPlayer.Audio` 与 `HKCU\Software\Classes\DPlayer.Playlist`（默认值、`FriendlyAppName` = `"D-player"`、`DefaultIcon`、`shell\open\command`）。
     - 幂等核对并按需更新 `HKCU\Software\Classes\Applications\D-player.exe`（`FriendlyAppName`、`DefaultIcon`、`shell\open\command` 及 `SupportedTypes` 子键下的 14 个后缀空字符串值）。
     - 对 `AudioConstants.AllOpenWithExtensions` 的全部 14 个后缀，幂等确保 `HKCU\Software\Classes\<ext>\OpenWithProgids` 下存在对应的 `DPlayer.Audio` 或 `DPlayer.Playlist` 空字符串值。
     - **严禁触碰** `Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\<ext>\UserChoice`。
     - 统计本次是否有任何键值被新建或修改（`bool changed`）；**仅当 `changed == true` 时**调用一次 `SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0x0000 /* SHCNF_IDLIST */, nint.Zero, nint.Zero)`。

---

## 6. 详细设计 —— Part B：`FluentMotion` 动效引擎与全应用交互打磨

### 6.1 统一叶子动效原语层（`Views/Animation/FluentMotion.cs` & `TactilePressBehavior.cs`）
- **命名空间**：`namespace DPlayer.Views.Animation;`（严格仅 `using System...;` 与按需 `using DPlayer.Models;`，无任何 `DPlayer.Views*` 依赖，`M2 = 0`）。
- **核心能力**：
  1. **高刷解锁与无障碍感知**：
     - `public const int HighRefreshFrameRate = 120;`
     - `public static bool? ForceAnimationOverride { get; set; }`（仅供单测确定性覆盖；生产环境为 `null`）。
     - `public static bool IsAnimationEnabled => ForceAnimationOverride ?? SystemParameters.ClientAreaAnimation;`
     - `CreateAnimation(double? from, double to, Duration duration, IEasingFunction? easing = null)`：统一调用 `Timeline.SetDesiredFrameRate(anim, HighRefreshFrameRate)`。
  2. **冻结标准缓动与时长令牌**：
     - `DecelerateEase`（冻结 `CubicEase { EasingMode = EaseOut }`）、`EmphasizedDecelerateEase`（冻结 `QuarticEase { EasingMode = EaseOut }`）、`AccelerateEase`（冻结 `CubicEase { EasingMode = EaseIn }`）、`TactileReleaseEase`（冻结 `BackEase { EasingMode = EaseOut, Amplitude = 0.22 }`）。
     - 标准时长：`PressInDuration = 90ms`、`PressOutDuration = 160ms`、`PopupEntranceDuration = 125ms`、`TabSwitchDuration = 145ms`、`DialogEntranceDuration = 155ms`、`PageEntranceDuration = 165ms`、`CrossfadeDuration = 220ms`。
  3. **防重入代际令牌与瞬态 `BitmapCache` 租约**：
     - 通过私有附加属性 `MotionTokenProperty` 为任意 `UIElement` 分配单调递增令牌。
     - `EnableTransientCache(UIElement target)` 在动画启动时挂载 `new BitmapCache { EnableClearType = false, RenderAtScale = 1.0, SnapsToDevicePixels = false }`；当最新令牌的 `Completed` 触发或元素 `Unloaded` 时，确定性执行 `target.CacheMode = null` 并调用 `BeginAnimation(..., null)` 卸除动画时钟、写回精确静态终值（`X = 0`, `Y = 0`, `Scale = 1`, `Opacity = 1`），彻底杜绝静态文字 ClearType 失效。
  4. **通用方向性进场原语 `FluentMotion.PlayEntrance(FrameworkElement target, double offsetX, double offsetY, Duration duration, double startOpacity = 0.0, bool useTransientCache = false)`**：
     - 若 `!IsAnimationEnabled` 或 `!target.IsLoaded`：立即清理残余动画时钟与 `CacheMode`，复位 `Opacity = 1` 与零偏移并返回。
     - 否则递增该元素的 `MotionToken`，确保 `RenderTransform` 包含可写 `TranslateTransform`，启动 `120 FPS` `Opacity` + `X/Y` 位移减速动画（全程保持 `IsHitTestVisible = true` 不吞点击），结束时卸载动画时钟与瞬态缓存。
  5. **模态弹窗浮现附加属性 `FluentMotion.EnableDialogEntrance="True"`**：
     - 挂载在弹窗根表面（如 `ShellSurfaceRoot`）上：在宿主的 `Loaded` 事件中自动执行一次 `155ms` 的居中微缩放（`0.965 → 1.0`）+ 淡入（`0.0 → 1.0`），完成后彻底清空 `RenderTransform` 动画时钟与缓存，保持弹窗文字锐利且不增加各弹窗 code-behind 行数。
  6. **弹性按压回弹附加属性 `TactilePressBehavior`（`FluentMotion.EnableTactilePress="True"` / `FluentMotion.PressScale="0.93"`）**：
     - 挂载在 `ButtonBase` 上：监听 `PreviewMouseLeftButtonDown`（`IsEnabled == true` 时 `90ms` 缩至 `PressScale`）与 `PreviewMouseLeftButtonUp` / `MouseLeave` / `LostMouseCapture` / `IsEnabledChanged`（`160ms` `TactileReleaseEase` 回弹至 `1.0`，完成后卸载 `ScaleTransform` 动画时钟）。

### 6.2 根治 4 处现有动画不顺滑问题
1. **`PlayQueueDrawer` 抽屉零卡顿开合（提取至 `Views/Controls/PlayQueueDrawer.Animation.cs`）**：
   - 将 `AnimateOpen`、`AnimateClose`、`ClearDrawerAnimations`、`GetHiddenSlideOffset` 从 `PlayQueueDrawer.xaml.cs` 移至分部文件 `PlayQueueDrawer.Animation.cs`（`PlayQueueDrawer.xaml.cs` 降至 `~480 LOC <= 588`）。
   - 滑入/滑出与遮罩渐变全部走 `FluentMotion` `120 FPS` 时间线，并在动画飞行期间为 `DrawerSlideContainer` 挂载瞬态 `BitmapCache`（`Completed` 与 `OnUnloaded` 立即置 `CacheMode = null`）。
   - 将原先挤在 `DispatcherPriority.Loaded`（撞上滑入第 1 帧）的 `RefreshUpNextIndices()`、`ScrollCurrentTrackIntoView()` 与 `RefreshCurrentPlaylistRows()` 延后至首帧提交后的 `DispatcherPriority.Background`（`IsOpen` 守卫不变），彻底消除点开抽屉瞬间的起手顿挫。
2. **`NowPlayingOverlayView` 沉浸页与底栏坞站高刷化**：
   - 舞台进出（`180ms`）与 `GlassDock` 显隐（`220ms`）统一接入 `FluentMotion` `120 FPS` 时间线；进出缩放淡入期间对 `OverlaySurfaceRoot` 启用瞬态 `BitmapCache`，停稳后立即清除 `CacheMode`；合并重复的 `SnapToCurrentLine` 布局脉冲。
3. **`PlaylistView` 过滤栏零重排伸缩 + 对称收起动画（`PlaylistView.FilterAndLocate.cs` & `PlaylistView.xaml`）**：
   - **宽窗内联框（`InlineFilterBorder`）**：不再动画化 `FrameworkElement.WidthProperty`（避免逐帧触发布局重排），固定 `Width="210"`、`RenderTransformOrigin="1,0.5"`，展开时运行 `150ms` `120 FPS` 的右锚定水平 `ScaleX (0.72 → 1.0)` + `TranslateX (10 → 0)` + `Opacity (0 → 1)`，停稳后卸载时钟。
   - **补齐对称收起动画**：无论是宽窗内联框还是窄窗下滑条（`SlideDownFilterBorder`），收起时不再 `0ms` 瞬断 `Collapsed`，而是运行 `125ms` 收起动画（内联框向右微缩淡出并恢复 `ToggleFilterButton`；下滑条 `TranslateY (0 → -8)` + `Opacity (1 → 0)`），动画完成且代际令牌匹配时再置 `Visibility = Collapsed`，并保证快速连按 `Ctrl+F` / `Esc` 时焦点与 `_inlineFilterVisible` / `_slideDownFilterVisible` 状态零错乱。
4. **`LyricsSmoothScrollController` 亚像素丝滑滚动与终帧像素对齐（`LyricsSmoothScrollController.cs`）**：
   - 将默认平滑滚动时长从 `220ms` 调整为更舒展的 **`280ms`**，采用四次方阻尼减速曲线 `1.0 - Math.Pow(1.0 - t, 4.0)`。
   - **消除尾段 1px 阶梯蠕动**：在 `t < 1.0` 的运动帧内，直接向 `_scrollViewer.ScrollToVerticalOffset` 传入连续浮点偏移 `Math.Clamp(current, 0.0, _scrollViewer.ScrollableHeight)`（不逐帧 `Math.Round` 到物理像素）；仅在 `t >= 1.0` 的终止帧以及 `immediate == true` 的瞬跳路径上执行 `SnapToDevicePixel(_animTargetOffset, GetDpiScaleY())`，兼顾运动丝滑度与静止文字像素锐度。

### 6.3 补齐 5 类高频过渡动效
1. **主内容区与音乐库方向性切页转场**：
   - **`Views/MainWindow.Motion.cs`**：
     - 当 `_vm.IsInitialized == true` 时：
       - 监听 `MainViewModel.IsLibraryViewActive` 切换（歌单视图 ↔ 音乐库视图）：对新显现的 `PlaylistPanel` 或 `LibraryPanel` 执行 `FluentMotion.PlayEntrance(..., offsetX: 0, offsetY: 8, PageEntranceDuration)`。
       - 监听 `Playlists.ViewedPlaylist` 切换（侧栏点选不同歌单，且当前处于歌单视图）：在 `PlaylistView` 的列表内容宿主上触发轻量级 `140ms` 进场（`offsetY: 6`, `startOpacity: 0.35`），若同帧伴随 `LocateCurrentTrack` 跨页定位，动画仅作用于外层宿主 `RenderTransform`，绝不干扰 `ListBox` 内部虚拟化滚动与脉冲高亮。
   - **`Views/Controls/LibraryView.Motion.cs` & `LibraryView.xaml`**：
     - 追踪 `LibraryViewModel.CurrentPage`（`Artists`、`Albums`、`ArtistDetail`、`AlbumDetail`）与 `IsSearchActive` 的层级深度（`Artists/Albums = 0`，`ArtistDetail = 1`，`AlbumDetail = 2`，`Search = 3`）：
       - 同级切换（`Artists ↔ Albums`）：纵向轻浮现（`offsetX: 0, offsetY: 8, 155ms`）；
       - 向下钻取（深度递增，如点进艺术家、点进专辑或进入搜索结果）：正向水平推入（`offsetX: +14, offsetY: 0, 165ms`）；
       - 返回上级（深度递减，如点击左上角 `<` 返回或退出搜索）：反向水平退回（`offsetX: -14, offsetY: 0, 165ms`）。
2. **全系 7 个模态玻璃弹窗与弹出菜单浮现**：
   - 在 `SettingsDialog`、`EqualizerDialog`、`NewPlaylistDialog`、`AddToPlaylistDialog`、`TrackPropertiesDialog`、`ConfirmDialog`、`PromptDialog` 的根表面容器上统一挂载 `motion:FluentMotion.EnableDialogEntrance="True"`（`155ms` `Scale 0.965 → 1.0` + `Opacity 0 → 1`，停稳卸载时钟）。
   - 在 `Themes/Controls.xaml` 的 `DarkContextMenuStyle` 与 `ComboBox` 下拉弹出框根 `Border`（以及 `PlayerBar` 输出菜单 / 窄窗竖向音量胶囊 `Popup` 内容根容器）中加入 `125ms` `120 FPS` 的打开淡入与 `-4px → 0` 微下拉过渡。
3. **弹窗内分段页签切换动效（`SettingsDialog` 5 页签 & `TrackPropertiesDialog.Motion.cs` 2 页签）**：
   - 记录上一次选中页签索引 `prevIndex`；弹窗加载完成后用户切换页签时，按 `direction = newIndex > prevIndex ? +1 : -1` 对目标页签面板执行 `145ms` 横向微滑入 + 淡入（`offsetX: direction * 10, offsetY: 0`），并将分段按钮选中态切换设为柔和过渡。
4. **右栏 `TrackInfoView` 封面收折过渡与切歌封面/氛围光交叉淡入（`TrackInfoView.xaml` & `TrackInfoView.Motion.cs`）**：
   - **氛围微光交叉淡入**：在 `AmbientGlowOverlay` 同级叠加一层 `AmbientGlowFadeOverlay`（`IsHitTestVisible="False"`, `Opacity="0"`）；当 `AlbumArtBytes` 或深浅主题变化且控件已加载时，将新主色画刷赋给顶层 `AmbientGlowFadeOverlay` 并用 `240ms` `120 FPS` 淡入至 `1.0`，完成后写回底层 `AmbientGlowOverlay.Background` 并将顶层归零隐藏。
   - **切歌封面柔和过渡**：当展开态或收起态封面因曲目切换更新非同源 `AlbumArtBytes` 时，对可见封面宿主执行 `200ms` 柔和显现（`startOpacity: 0.35 → 1.0`）。
   - **收起/展开封面平滑过渡**：用户点击切换 `IsCoverCollapsed` 时，对新切换显示的 `CollapsedHeaderGrid`（向上收拢 `offsetY: -8 → 0`）或 `ExpandedHeaderScroll`（向下展开 `offsetY: +8 → 0`）执行 `155ms` 方向性进场。
5. **核心播控按钮触感按压回弹**：
   - 在 `PlayerBar.xaml`（中央 `46×46` `PlayPauseButton` 宝石球设为 `PressScale="0.91"`，左右传输键与底栏功能小钮设为 `PressScale="0.93"`）、`NowPlayingOverlayView.xaml` 悬浮 `GlassDock` 传输按钮、`MiniPlayerWindow.xaml` 三枚常驻传输按钮上统一挂载 `motion:FluentMotion.EnableTactilePress="True"`。

---

## 7. 留给实现者的裁量空间（Left to the Builder）

- `SingleInstancePipeServer` 内部并发连接的 `CancellationTokenSource` 组织细节，只需确保 `Dispose()` 在 `<= 100ms` 内干净退出且无悬挂 `ObjectDisposedException`。
- `FluentMotion` 内部附加属性与动画完成回调的具体封装拆法，只要满足纯叶子命名空间（`M2 = 0`）、`120 FPS`、`ClientAreaAnimation == false` 同步直达终态、以及动画结束 `CacheMode == null` & 时钟清零即可。
- `Themes/Controls.xaml` 中 `ContextMenu` / `ComboBox` `Popup` 进场触发器使用 XAML `Storyboard`（带 `Storyboard.DesiredFrameRate="120"`）还是附加属性实现，由实现者择最简洁且兼容双主题热切的方式落地。

---

## 8. 测试与验收门禁（Verification Plan）

1. **自动化单测与契约单测（目标净增 `55+` 条默认测试）**：
   - `AudioConstants` / `PlaylistFileFormats` 后缀一致性与 `DPlayerDataPaths.GetSingleInstancePipeName()` 分桶隔离测试；
   - `SingleInstanceWireProtocol` 正常/空参/超长/损坏帧序列化往返 + `SingleInstancePipeServer` / `SingleInstancePipeClient` 真实本地命名管道并发多连接（模拟资源管理器同时拉起 8 个进程）与早鸟缓冲排空测试；
   - `ExternalOpenArgumentNormalizer` & `ExternalOpenPathResolver`（引号、`file://` URI、CLI 开关跳过、单音频、`.cue` 分轨展开、同批次 `.cue` + 整轨音频去重、文件夹递归展开、`.m3u8` 分流）单测；
   - `ExternalLaunchCoordinator` + `MainViewModel`（`FakeTimeProvider` 验证 `150ms` 突发聚合与 `600ms` 上限、空参 `0ms` 即时唤醒、冷启动有外部待播项跳过旧断点警告、方案 A 隐藏队列 `"外部打开"` 零污染现有歌单、`.m3u8` 导入自动起播首曲、迷你悬浮窗保持 vs 主窗唤醒策略）单测；
   - `ShellIdentitySpec` `ProgId` / `OpenCommand` / `DefaultIcon` / 14 种后缀映射纯函数单测；
   - `D-player.Core/Models/MotionModels.cs` 纯动效方向与阻尼插值策略运行时单测（保持 `Tests/` 100% 零 WPF 引用），配合 `Tests/Views/` 下针对 `FluentMotion` / `TactilePressBehavior` 及各 XAML/分部类的源码与结构契约单测（锁定 `120 FPS` 时间线、`ClientAreaAnimation` 无障碍回退、瞬态 `BitmapCache` 卸载、`M2 = 0`、`MainWindow.xaml.cs <= 575`、`PlayQueueDrawer.xaml.cs <= 588`、`TrackPropertiesDialog.xaml.cs <= 450`、`LibraryAlbumDetailView.xaml.cs <= 490`、双色板 `70/70` 镜像键，并同步演进 `PlaylistFilterContractTests` 对零重排伸缩与收起动画的契约断言）。
2. **全量门禁与发布校验**：
   - `tools/verify-gates.ps1 -Full -Audio`（门禁 1/2/3 + 9 条真实音频测试全绿，`0W / 0E`）；
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1`（`M2=0, M3=0, M4=25/2/2/2/3/2, M5 Core+WPF (>600)=0, M6=none`）；
   - `D-player.WinUI/` `git diff` 严格为空；
   - Release `win-x64` 单文件 `D-player.exe` 发布成功（`0` 个散落 `.dll`）。
