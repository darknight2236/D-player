# D-player Phase 46 设计：琉璃迷你悬浮窗（Mini Floating Player）

> 日期：2026-12-29 · 状态：用户已审阅定稿 · 范围：`D-player.Core` + WPF 主壳（`D-player.WinUI/` 严格 0 diff）

## 1. 意图与动机

阶段 44 交付了前台沉浸式「正在播放」页与 `F11` 真全屏，阶段 45 交付了无底框可穿透的双行桌面歌词。在用户将 D-player 退到后台处理编码、文档或网页浏览的日常伴听场景中，当用户不仅想无感看词，还希望在屏幕角落保留一张精致轻巧的卡片——随手瞄一眼专辑封面与曲名、点按切歌、拖动进度或滚轮微调音量——此前仍需切回完整主窗口或打开托盘右键菜单。

本阶段补齐阶段 45 规划时留出的另一半后台伴听拼图——**置顶琉璃迷你悬浮窗（Mini Player）**：
1. **「主窗 ↔ 迷你窗」互斥接力**：迷你悬浮窗作为主窗口的后台浓缩态，与主窗口二选一接力展示（不会出现完整主窗与迷你窗两套播控同屏重叠）；而阶段 45 的双行桌面歌词保持独立，可与迷你窗同屏默契配合。
2. **手动呼出 + 最小化自动接力双触发**：既可通过主窗口标题栏右上角入口、快捷键 `Ctrl + Shift + M` 或系统托盘菜单随时手动切入，也可在设置中开启「最小化主窗口时自动切换为迷你悬浮窗」。
3. **A1 常驻三键琉璃胶囊（`348 × 88 DIP` 可视卡片）+ 全程零抢焦点**：采用分层像素半透琉璃、当前专辑封面动态主色氛围光、124° Aero 折射微光与鼠标跟随泛光，搭配 `ShowActivated="False"` 与 `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`，在后台非激活态下恒定保持通透质感，且点击切歌、拖动进度、滚轮调音全程不抢夺底层活动窗口焦点。

## 2. 目标 / 非目标 / 反目标

**目标**

- 采用用户确认的**接力模式 1（「主窗 ↔ 迷你窗」互斥接力）**：
  - 手动切入迷你模式时：若主窗口当前处于沉浸播放页或 `F11` 真全屏，先安全退出沉浸页恢复常规/最大化窗口状态记忆，随后收起主窗口（最小化至任务栏；若原本已隐藏于系统托盘则维持隐藏在托盘），并置顶弹出迷你悬浮窗；
  - 开启「最小化主窗口时自动切换为迷你悬浮窗」（默认关闭）后：用户在主窗口点击 `—` 最小化（或由任务栏最小化主窗口）时，自动置顶弹出迷你悬浮窗；而开启「关闭到系统托盘」并点击主窗口 `×` 时，维持既有“彻底静默收进托盘”的语义，不自动弹出迷你窗；
  - 从任意路径还原主窗口（点击迷你窗右上「还原主窗口」按钮、双击迷你窗左侧专辑封面、点击任务栏图标还原主窗口、双击托盘图标或点击托盘「显示主窗口」）时，迷你悬浮窗立即自动隐藏并恢复主窗口；
  - 点击迷你窗右上角 `×` 时，仅收起迷你悬浮窗（主窗口保持最小化或托盘隐藏，后台音频与桌面歌词继续运行，不退出程序）。
- 采用用户确认的**视觉方案 A1（`348 × 88 DIP` 常驻三键琉璃胶囊）**：
  - **左侧**：`60 × 60 DIP` 圆角专辑封面（`CornerRadius="12"`，无封面或未加载曲目时展示音符矢量占位；悬停浮现轻微还原角标提示，**双击封面**直接还原主窗口）；
  - **中部**：上排展示加粗曲名（单行省略）与右上角悬停渐显的三枚 `21 × 21 DIP` 纯矢量微钮（`[桌面歌词开关] [还原主窗口] [关闭 ×]`，桌面歌词开启时首枚图标以 `AccentPrimary` 高亮）；中排展示「艺术家 · 专辑」（单行省略）；下排常驻等宽时间读数（`当前时间` / `总时长`）与极细圆角可交互进度条（支持单击任意位置瞬时跳转与拖拽定位）；
  - **右侧**：常驻三枚播控键——`上一首`（`26 × 26`）、**`34 × 34` 紫罗兰琉璃宝石播放/暂停球**（延续主界面 `PlayerBar` 标志性光弧质感）、`下一首`（`26 × 26`）；
  - **滚轮调音 HUD**：光标位于迷你窗任意区域滚动鼠标滚轮时，按 `±5%` 步进调节音量（若此前处于静音且向上滚轮加音量，沿用 `PlayerViewModel.AdjustVolumeByStep` 既有行为），并在卡片顶部居中淡入胶囊音量 HUD（喇叭/静音图标 + 迷你音量条 + `VolumePercentText` 等宽百分比），停止滚动 `950 ms` 后自动淡出。
- 采用用户确认的**路线一（无 `Owner` 分层半透琉璃浮窗 + 封面氛围光 + Core 纯函数接力控制器）**：
  - `MiniPlayerWindow` 保持 `Owner = null`、`ShowInTaskbar = false`、`ShowActivated = false`、`Topmost = true`、`WindowStyle = WindowStyle.None`、`AllowsTransparency = true`、`Focusable = false`，挂载 `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`、`SWP_NOACTIVATE | SWP_FRAMECHANGED` 与 `WM_MOUSEACTIVATE -> MA_NOACTIVATE (3)`；
  - 内部复用 `AlbumAccentSampler.GetAmbientGlowBrush` 动态封面氛围光、`AeroSheenOverlay` 与 `PointerRevealOverlay`，并采用双层轻量偏移圆角描边模拟柔和外投影（**零 `DropShadowEffect` / `BlurEffect` GPU 离屏位图开销**）。
- 打通四处入口与持久化：
  1. 主窗口自绘标题栏 `TitleBar` 右上角新增「迷你悬浮窗」图标按钮（位于最小化按钮 `MinButton` 左侧，仅主窗口显示，模态对话框隐藏）；
  2. 主窗口快捷键 **`Ctrl + Shift + M`**（切入迷你悬浮窗，同步纳入 `WindowShortcutCatalog`）；
  3. 系统托盘右键菜单新增可勾选的 `迷你悬浮窗` 菜单项；
  4. 设置弹窗「常规（`PageGeneral`）」页新增「迷你悬浮窗」配置卡片（含「最小化主窗口时自动切换为迷你悬浮窗」开关与「重置默认位置」按钮，支持取消回滚与原子保存）；
  - `MiniPlayerAutoOpenOnMinimize`、`MiniPlayerLeft`、`MiniPlayerTop` 持久化至 `%LocalAppData%\D-player\settings.json`，启动或显示器拓扑变更时自动执行虚拟桌面边界防越界夹紧；迷你模式开关态 `IsOpen` 为纯会话态（重启程序默认正常打开主窗口）。

**非目标（本阶段不做）**

- 迷你悬浮窗下挂可展开的播放队列抽屉或内嵌滚动歌词（看词已由阶段 45 双行桌面歌词独立承担，队列管理回到主窗口完成）。
- 迷你悬浮窗自由拉伸尺寸（A1 胶囊采用固定黄金尺寸，仅支持全卡自由拖拽位置）。
- 迷你悬浮窗鼠标穿透锁定（迷你窗核心职责即随手播控，点击穿透仅属于桌面歌词）。
- 全局系统级 `RegisterHotKey`（后台时可通过迷你窗原地按钮与系统托盘直接操作）。
- `D-player.WinUI/` 任何改动。

**反目标（做到了也算失败）**

- 把 `MiniPlayerWindow.Owner` 设为主窗口，导致主窗口最小化或 `Hide()` 时迷你窗被 Windows 连带隐藏；或漏设 `ShowActivated="False"` 导致迷你窗弹出瞬间抢走外部窗口或主窗口焦点。
- 点击迷你窗切歌、拖动进度、滚轮调音量或开关桌面歌词时，把用户正在输入的编辑器、浏览器或全屏无边框应用切失焦。
- 主窗口已还原显示在前台时，迷你悬浮窗仍然同时悬在屏幕上造成双播控重叠；或输出设备报错唤醒主窗口弹模态 `ConfirmDialog` 时迷你窗仍置顶遮挡报错弹窗。
- 在普通模态弹窗（`SettingsDialog`、`EqualizerDialog`、`NewPlaylistDialog`、`ConfirmDialog`）共用 `TitleBar` 的右上角误露出「迷你悬浮窗」按钮。
- 退出 D-player 时因无 `Owner` 的 `MiniPlayerWindow` 未被宿主显式销毁而导致后台进程残留。
- 使用 `DropShadowEffect` / `BlurEffect` 或对包含文字的卡片做亚像素缩放变换导致高分屏字体发虚。

## 3. 约束

- `D-player.Core` 与 `Tests/D-player.Tests.csproj` 保持 `net11.0-windows`，100% WPF-free & WinRT-free。
- `D-player.WinUI/` 严格维持 **0 diff**，且通过 Gate 3 编译（`0W / 0E`）。
- `IPlaybackService` 维持 **25 个成员**（M4）；其余 5 个受审计公开接口（`IPlaylistService = 2`、`ISettingsPersistence = 2`、`ITrackMetadataReader = 2`、`ILibraryScannerService = 3`、`ILibraryCache = 2`）成员数全部不变。
- 耦合审计（`tools/coupling-audit/Invoke-CouplingAudit.ps1`）：`M2 = 0`（零命名空间环路）、`M3 = 0`（`DPlayer.Models` 严禁引用 `DPlayer.ViewModels` / `DPlayer.Services`）、`M5`（Core + WPF 受扫描层目录 `.cs` > 600 行）= `0`、`M6 = none`。
  - 高水位文件保护：`PlaylistsViewModel.cs`（588）、`PlayQueueDrawer.xaml.cs`（588）、`PlaylistViewModel.cs`（581）、`DesktopLyricsWindowHost.cs`（578）、`MainViewModel.cs`（569）、`MainWindow.xaml.cs`（567）、`SystemTrayHost.cs`（530）均严守 `<= 600 LOC`，且继续满足阶段 45 既有契约单测的紧凑上限（`MainWindow.xaml.cs <= 575 LOC`、`SettingsDialog.xaml.cs <= 430 LOC`）；**【工程裁定】** Core 门面扩展拆入 `MainViewModel.MiniPlayer.cs` partial，主窗口与设置弹窗的迷你窗接线分别拆入 `Views/MainWindow.MiniPlayer.cs` 与 `Views/Dialogs/SettingsDialog.MiniPlayer.cs` partial 文件（保持原单测零修改通过），WPF 迷你窗拆入独立命名空间 `DPlayer.Views.MiniPlayer`（仅单向被 `DPlayer.Views` 引用，内部接收基类 `System.Windows.Window` 宿主引用，**严禁反向 `using DPlayer.Views;`、`using DPlayer.Views.Controls;`、`using DPlayer.Views.Dialogs;` 或与 `DPlayer.Views.DesktopLyrics` 互相耦合**）。
- 新增色板画刷键必须在 `Themes/Palettes/DarkTwilight.xaml` 与 `LightFrost.xaml` 中 **100% 镜像对齐**（通过 `ThemePaletteParityTests`），视图/控件仅用 `{DynamicResource}` 引用色板画刷，不在 `GradientStop.Color` 上绑 `DynamicResource`，不在 XAML 写 `ClearTypeHint="Enabled"`。
- 新增快捷键 `Ctrl + Shift + M` 必须完整接入 `WindowShortcutAction` / `WindowShortcutResolver` / `WindowShortcutCatalog`（通过 `WindowShortcutCatalogTests`）。
- 全程 Debug / WinUI / Release 单文件发布 `0 警告 / 0 错误`，零 `#pragma warning disable` / `<NoWarn>`，零新 NuGet 包，Release 单文件发布保持 **0 个第三方原生 DLL**。

## 4. 技术方案对比（用户已选定路线一）

| 方案 | 做法简述 | 取舍与结论 |
|---|---|---|
| **路线一（已选定）：无 `Owner` 分层半透琉璃浮窗 + 封面氛围光 + Core 纯函数接力控制器** | `D-player.Core` 提供纯同步 `MiniPlayerSessionController` 与 `MiniPlayerLayoutPolicy`；WPF `DPlayer.Views.MiniPlayer` 托管无 `Owner`、`ShowActivated="False"`、`AllowsTransparency="True"` 的 `MiniPlayerWindow`，叠合双主题琉璃底色、`AlbumAccentSampler` 封面主色光晕、`AeroSheenOverlay` 与 `PointerRevealOverlay` 及双层无位图柔影边框。 | **采用**。在 99% 处于 `WS_EX_NOACTIVATE` 非激活后台态下仍 100% 保持温润半透与高对比度，拖拽丝滑无滞后、全程零抢焦点，严守 M2/M3/M5 架构红线。 |
| **路线二：`SingleBorderWindow` + Win11 原生 DWM 亚克力或未公开 `SetWindowCompositionAttribute`** | 依赖 `DWMSBT_TRANSIENTWINDOW` 或未公开 `ACCENT_ENABLE_ACRYLICBLURBEHIND` 实现实时背景高斯模糊。 | **放弃**。公开 DWM 亚克力在窗口非激活时被系统强行退回纯色；未公开模糊 API 在 Win11 22H2–24H2 上存在拖拽严重滞后掉帧与直角阴影溢出缺陷。 |
| **路线三：单窗口原地缩放变形** | 不建独立浮窗，直接把 `MainWindow` 隐藏主区并缩小为 `348 × 88` 置顶。 | **放弃**。与 `MainWindow` `600 × 500` 最小尺寸及全屏几何记忆冲突，且无法安全常驻 `WS_EX_NOACTIVATE`，点击切歌会抢夺外部窗口焦点。 |

## 5. 核心状态机、几何策略与接力行为

### 5.1 Core 模型与几何策略（`D-player.Core/Models/MiniPlayerModels.cs`）

1. **尺寸与定位常量（`MiniPlayerLayoutPolicy`）**：
   - 可视卡片尺寸：`CardWidth = 348.0`（DIP），`CardHeight = 88.0`（DIP）；
   - 外层柔影透明留白：`ShadowMarginDip = 10.0` → 实际浮窗外框尺寸固定为 **`WindowWidth = 368.0`（DIP），`WindowHeight = 108.0`（DIP）**；
   - 默认主屏工作区右上角安全留白：`TopRightWorkAreaMarginDip = 16.0`（外框距 `primaryWorkArea.Right` / `Top` 各 `16 DIP`，对应可视卡片距屏幕右上边缘 `26 DIP`）；
   - 滚轮音量步进与 HUD 停留常量：`WheelVolumeStep = 0.05f`（`±5%`），`VolumeHudVisibleMs = 950`。
2. **纯函数坐标解析与防越界夹紧**：
   - `ResolveBounds(double? savedLeft, double? savedTop, DesktopRect primaryWorkArea, DesktopRect virtualScreen)`（复用阶段 45 已在 `DPlayer.Models` 定义的 `DesktopRect`）：
     - 若 `savedLeft` 或 `savedTop` 为 `null` 或非有限数：定位在 `primaryWorkArea` 右上角（`Left = primaryWorkArea.Right - WindowWidth - TopRightWorkAreaMarginDip`，`Top = primaryWorkArea.Top + TopRightWorkAreaMarginDip`）；
     - 随后统一将 `(Left, Top)` 夹紧在 `[virtualScreen.Left, Math.Max(virtualScreen.Left, virtualScreen.Right - WindowWidth)]` 与 `[virtualScreen.Top, Math.Max(virtualScreen.Top, virtualScreen.Bottom - WindowHeight)]` 内，确保副屏拔出或分辨率变化后迷你窗绝不会遗落在屏幕外。

### 5.2 互斥接力会话控制器（`D-player.Core/ViewModels/MiniPlayerSessionController.cs`）

- 维护状态：
  - `IsOpen`（会话态 `bool`，启动恒为 `false`，**不**落盘）
  - `AutoOpenOnMinimize`（持久化 `AppSettings.MiniPlayerAutoOpenOnMinimize`，默认 `false`）
  - `SavedLeft` / `SavedTop`（持久化 `AppSettings.MiniPlayerLeft` / `MiniPlayerTop`，默认 `null`）
- 事件契约：
  - `event Action? StateChanged`（`IsOpen` 或 `AutoOpenOnMinimize` 变化时触发）
  - `event Action? BoundsResetRequested`（设置弹窗预览重置位置或取消回滚边界时触发）
  - `event Action? MinimizeMainWindowRequested`（手动进入迷你模式时通知 WPF 宿主收起可见主窗口）
  - `event Action? RestoreMainWindowRequested`（用户从迷你窗请求展开回主窗口时通知 WPF 宿主还原激活主窗口）
- 核心接力转换规则（100% 可零 UI 单元测试）：
  1. `Initialize(AppSettings settings)`：启动静默水化 `AutoOpenOnMinimize`、`SavedLeft`、`SavedTop`（非有限坐标清为 `null`，不写盘）。
  2. **手动进入（`EnterMiniMode()`）**：置 `IsOpen = true`，触发 `StateChanged` 与 `MinimizeMainWindowRequested`（主窗口宿主若当前处于沉浸播放页则先关闭沉浸页，再将可见主窗口置为 `WindowState.Minimized`）。
  3. **主窗口最小化回调（`NotifyMainWindowMinimized(bool isProgrammaticForMiniMode, bool hasBlockingModal)`）**：
     - 若 `isProgrammaticForMiniMode` 为 `true`（由步骤 2 主动触发的最小化）：保持 `IsOpen = true`，不重复动作；
     - 若为用户点击 `—` / 任务栏最小化：当 `AutoOpenOnMinimize && !hasBlockingModal && !IsOpen` 时，自动置 `IsOpen = true` 并触发 `StateChanged`。
  4. **主窗口还原/唤出回调（`NotifyMainWindowRestored()`）**：
     - 无论迷你窗此前是手动打开还是最小化自动弹出，只要主窗口恢复至前台可见非最小化态（任务栏点击还原、托盘双击/「显示主窗口」、单实例跨进程唤醒或音频设备报错强制唤醒主窗），若 `IsOpen == true`，立即置 `IsOpen = false` 并触发 `StateChanged` 收起迷你窗，严格保证互斥。
  5. **从迷你窗还原主界面（`ExitMiniModeAndRestoreMainWindow()`）**：
     - 置 `IsOpen = false`，触发 `StateChanged`，并触发 `RestoreMainWindowRequested`。
  6. **从迷你窗仅关闭挂件（`DismissMiniWindow()`，对应迷你窗 `×` 或托盘取消勾选 `迷你悬浮窗`）**：
     - 若 `IsOpen == true`，仅置 `IsOpen = false` 并触发 `StateChanged`，**不**触发 `RestoreMainWindowRequested`（主窗口继续留在任务栏最小化态或系统托盘隐藏态）。
  7. **切换语义（`ToggleMiniMode()`，供托盘菜单使用）**：
     - `IsOpen == false` → `EnterMiniMode()`；`IsOpen == true` → `DismissMiniWindow()`。
  8. **与阶段 44 沉浸播放页 / 阶段 45 桌面歌词的三方联动（【工程裁定】）**：
     - `MainViewModel` 维护主窗口后台化标志 `IsMainWindowBackgrounded`（主窗口最小化或 `Hide()` 收进托盘时为 `true`，主窗口前台可见非最小化时为 `false`）；
     - 桌面歌词的沉浸页退让条件收敛为 **`NowPlayingSession.IsOpen && !IsMainWindowBackgrounded && !MiniPlayer.IsOpen`**：当用户在沉浸播放页打开期间点击 `—` 最小化（或通过 `Win+D` / 任务栏最小化自动弹出迷你窗）时，沉浸页已不在屏幕上展示，桌面歌词立即自动解除抑制，与迷你悬浮窗同屏配合（迷你窗右上角的桌面歌词按钮也可即时显隐歌词）；当后续还原主窗口且主窗口仍停留在沉浸播放页时，桌面歌词再自动退让。
  9. **设置弹窗预览、取消回滚与保存**：
     - 提供与阶段 45 同构的 `MiniPlayerDialogSnapshot CaptureSnapshot()`、`PreviewSettings(bool autoOpenOnMinimize, bool resetPosition)`（零写盘，`resetPosition == true` 时清空内存坐标并触发 `BoundsResetRequested`）、`RestoreSnapshot(MiniPlayerDialogSnapshot)`（零写盘）与 `ApplySavedSettings(bool autoOpenOnMinimize, bool resetPosition)`。

## 6. WPF 迷你悬浮窗、视觉层与宿主生命周期（`DPlayer.Views.MiniPlayer`）

### 6.1 浮窗宿主与无 `Owner` 生命周期（`MiniPlayerWindowHost.cs`）

- 构造函数接收 `(Window mainWindow, MainViewModel vm, Func<bool> hasOpenModalChild, Action restoreMainWindow)`（仅依赖 WPF 基类 `Window` 与 Core，彻底杜绝与 `DPlayer.Views` 的反向命名空间环路）。
- **惰性创建**：启动时若未进入迷你模式，**零 `MiniPlayerWindow` 实例分配**；仅当 `vm.MiniPlayer.IsOpen` 首次变为 `true` 时创建单例 `MiniPlayerWindow`（关闭时仅 `Hide()` 复用，降低反复最小化时的视觉树重建开销）。
- **主窗状态接力编排**：
  - 监听 `vm.MiniPlayer.MinimizeMainWindowRequested`：**【工程裁定】** 将 `_isProgrammaticMinimize = true` 守卫覆盖整个“退出沉浸全屏 + 最小化主窗口”区间——若 `vm.IsNowPlayingOpen` 为 `true`，先在守卫内调用 `vm.CloseNowPlaying()`（确保 `F11` 全屏先经 `WindowFullscreenController` 安全恢复常规/最大化几何，且期间产生的 `StateChanged(Normal/Maximized)` 不会误触发 `NotifyMainWindowRestored()` 把刚打开的迷你窗关掉），随后若 `mainWindow.IsVisible && mainWindow.WindowState != WindowState.Minimized` 则执行 `SystemCommands.MinimizeWindow(mainWindow)`（或 `mainWindow.WindowState = WindowState.Minimized`），并在 `finally` 中复位守卫与同步 `vm.SetMainWindowBackgrounded(true)`。
  - 监听 `mainWindow.StateChanged` 与可见性变化：
    - `mainWindow.WindowState == WindowState.Minimized` → 同步 `vm.SetMainWindowBackgrounded(true)`，并调用 `vm.MiniPlayer.NotifyMainWindowMinimized(_isProgrammaticMinimize, hasOpenModalChild())`；
    - `!_isProgrammaticMinimize && mainWindow.IsVisible && mainWindow.WindowState != WindowState.Minimized` → 同步 `vm.SetMainWindowBackgrounded(false)`，并调用 `vm.MiniPlayer.NotifyMainWindowRestored()`。
  - 同时提供 `NotifyMainWindowHiddenToTray()` 与 `NotifyMainWindowRestored()` 供 `MainWindow` 在 `CloseToTray` `Hide()` 及 `RestoreFromTray()` `Show()`（`WindowState` 未变但 `IsVisible` 翻转）时显式同步后台态与收起迷你窗。
- **坐标防抖与显示器热拔插**：
  - 拖拽结束后经 `400 ms` `DispatcherTimer` 防抖夹紧并调用 `vm.MiniPlayer.UpdateSavedPosition(left, top, persist: true)`；
  - 订阅 `SystemEvents.DisplaySettingsChanged` 自动重夹紧（在 `Dispose()` 中严格退订，并在关闭窗口前 flush 未落盘坐标）。
- **退出清理与外部 `WM_CLOSE` 防护**：
  - `MiniPlayerWindow.OnClosing` 在非宿主销毁期间拦截 `e.Cancel = true` 并转为 `DismissRequested`（等同点迷你窗 `×`），防止外部窗口工具误毁单例句柄；
  - `MainWindow.Window_Closing` 在 `CloseToTray` 的 `Hide(); return;` 早退分支**之后**（真退出路径）调用 `_miniPlayerHost?.Dispose()` 显式销毁浮窗，配合 `App.ShutdownMode = ShutdownMode.OnMainWindowClose` 确保进程干净退出。

### 6.2 Win32 不抢焦点保证与 A1 胶囊视觉实现（`MiniPlayerWindow.xaml(.cs)`）

1. **零抢焦点三保险**：
   - XAML 根节点声明 `WindowStyle="None"`、`AllowsTransparency="True"`、`Background="Transparent"`、`Topmost="True"`、`ShowInTaskbar="False"`、**`ShowActivated="False"`**、`ResizeMode="NoResize"`、`Focusable="False"`、`Width="368"`、`Height="108"`、`UseLayoutRounding="True"`、`SnapsToDevicePixels="True"`（不设 `Owner`，所有内部按钮与进度滑块均设 `Focusable="False"`、`IsTabStop="False"`）；
   - `OnSourceInitialized` 为 `HWND` 置位 `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` 并通过 `SetWindowPos(..., SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED)` 立即刷新，同时挂载 `WM_MOUSEACTIVATE (0x0021) -> MA_NOACTIVATE (3)` 钩子。
2. **A1 胶囊分层视觉结构（内卡 `348 × 88 DIP`，`Margin="10"`，`CornerRadius="16"`）**：
   - **无位图双层柔影底框**：在主卡片下层放置两层 `IsHitTestVisible="False"` 的低透明度圆角 `Border`（外扩柔影与下移 `3 DIP` 近影，画刷由双色板动态提供），零 `DropShadowEffect` 离屏渲染；
   - **卡片主体层叠**：
     1. 双色板镜像底色 `MiniPlayerSurfaceBackground` + 边缘高光描边 `MiniPlayerBorderBrush`；
     2. 左侧局部叠加 `AlbumAccentSampler.GetAmbientGlowBrush(AlbumArtBytes, ThemeManager.IsDarkEffective)`（监听 `PlayerViewModel.AlbumArtBytes` 与 `ThemeManager.EffectiveThemeChanged` 实时切换封面氛围光）；
     3. 内容三列网格（`Padding="12,10"`）：
        - **Col 0（`60 × 60` 专辑封面框）**：`CornerRadius="12"` 裁剪封面图（无图回落音符占位），悬停渐显半透遮罩与展开图标，`MouseLeftButtonDown` 检测 `e.ClickCount == 2` 时触发 `RestoreRequested`（单击仍允许按住拖拽整窗！）；
        - **Col 1（中部信息与进度区，`Margin="12,0,10,0"`）**：
          - 顶行两列 `Grid`（`*` + `Auto`）：左列粗体曲名（`13px SemiBold`，单行 `CharacterEllipsis`，无曲目回退 `"D-player"`）；右列悬停渐显工具组（`160 ms` 淡入）：
            - `MiniLyricsToggleButton`（`21 × 21`，`Icon.DesktopLyrics`，开启时 `AccentPrimary` 着色，`ToolTip="桌面歌词 (Ctrl+D)"`）；
            - `MiniRestoreButton`（`21 × 21`，展开对角箭头 `Icon.ExpandWindow`，`ToolTip="还原主窗口 (Ctrl+Shift+M)"`）；
            - `MiniCloseButton`（`21 × 21`，`Icon.Close`，悬停红底白字 `CloseButtonHoverBrush`，`ToolTip="收起迷你悬浮窗"`）；
          - 中行次要副标题（`11.5px`，`ForegroundSecondary`，拼接非空 `Artist · Album`，仅有其一显示单项，无曲目显示 `"未加载曲目"`）；
          - 底行进度区：上方左右两端等宽时间标签（`Position` / `Duration`，`TabularCaptionText` 风格 `11px`）+ 下方紧凑圆角进度 `Slider`（复用 `PlayerBar` 同款 `handledEventsToo: true` 单击任意轨道位置瞬跳 + `Thumb` `DragStarted` / `DragCompleted` 绑定 `SeekStartedCommand` / `SeekCompletedCommand`，未加载曲目时 `IsEnabled="False"`）；
        - **Col 2（右侧常驻三键组）**：
          - `MiniPrevButton`（`26 × 26`，`Icon.Prev`，绑定 `Playlists.PrevTrackCommand`）；
          - `MiniPlayPauseButton`（`34 × 34` 紫罗兰宝石球，复用 `PlayOrbFillBrush` / `PlayOrbBorderBrush` / `PlayOrbHoverFillBrush` + 顶部高光白弧 + `PlayStateToIcon`，无当前曲时回落 `MainViewModel.TogglePlayPauseCommand`）；
          - `MiniNextButton`（`26 × 26`，`Icon.Next`，绑定 `Playlists.NextTrackCommand`）；
     4. 顶层叠加 `AeroSheenOverlay`（圆角裁剪内）与 `PointerRevealOverlay`（`CornerRadius="16"`），以及顶部居中的胶囊音量 HUD `Border`（滚轮触发时淡入，重置 `950 ms` `DispatcherTimer` 后淡出）。
3. **丝滑拖拽移动**：
   - 在非按钮、非进度 `Slider` 区域按下鼠标左键（单击封面未达双击时也可跟手拖动，双击则在第二次按下时立即取消拖拽并还原主窗），先校验 `CaptureMouse()` 成功后基于物理屏幕 `GetCursorPos` 差值按当前窗口 DPI 更新 `Left / Top` 并实时夹紧于 `VirtualScreen` 内；释放或意外 `LostMouseCapture` 且坐标有变化时触发 `UserPositionChanged`。

## 7. 四处入口、持久化字段与主题资源扩展

### 7.1 四处入口细节

1. **主窗口标题栏入口（`Views/Controls/TitleBar.xaml(.cs)` & `Views/MainWindow.xaml`）**：
   - `TitleBar` 新增 `bool ShowMiniMode` 依赖属性（**默认 `false`**，确保 `SettingsDialog`、`EqualizerDialog`、`NewPlaylistDialog`、`ConfirmDialog` 等所有共用 `TitleBar` 的弹窗默认完全不显示该按钮！仅 `MainWindow.xaml` 的 `WindowTitleBar` 显式设 `ShowMiniMode="True"`）；
   - 在 `MinButton` 左侧放置 `MiniModeButton`（`Style="{StaticResource TitleBarCaptionButtonStyle}"`，`shell:WindowChrome.IsHitTestVisibleInChrome="True"`，`ToolTip="迷你悬浮窗 (Ctrl+Shift+M)"`，`AutomationProperties.Name="迷你悬浮窗"`，图标采用 `Icon.MiniPlayer`），点击触发路由事件或调用 `(Window.GetWindow(this)?.DataContext as MainViewModel)?.EnterMiniPlayer()`。
2. **主窗口快捷键（`D-player.Core/Models/WindowShortcutAction.cs` & `Views/MainWindow.xaml.cs`）**：
   - `WindowShortcutAction` 新增 `EnterMiniPlayer`；
   - `WindowShortcutResolver.Resolve` 放行 `ShortcutModifiers.Control | ShortcutModifiers.Shift` 修饰键组合，映射 `(ShortcutKey.M, ShortcutModifiers.Control | ShortcutModifiers.Shift)` → 非连发且无模态/菜单阻塞时返回 `WindowShortcutAction.EnterMiniPlayer`；
   - `WindowShortcutCatalog.Groups` 在「导航与列表」分组新增 `("Ctrl + Shift + M", "切换迷你悬浮窗", [WindowShortcutAction.EnterMiniPlayer])`。
3. **系统托盘右键菜单（`Views/SystemTrayHost.cs`）**：
   - 在桌面歌词分组内（或紧邻其上方）新增 `迷你悬浮窗` 菜单项（`IsCheckable = false`，弹出前同步 `IsChecked = _vm.IsMiniPlayerOpen`、`IsEnabled = !hasModal`），点击调用 `_vm.ToggleMiniPlayer()`。
4. **设置弹窗卡片（`Views/Dialogs/MiniPlayerSettingsSection.xaml(.cs)` & `SettingsDialog.xaml(.cs)`）**：
   - 挂载于 `SettingsDialog.xaml` 的「常规（`PageGeneral`）」页底部（`DesktopLyricsSection` 下方）：
     - `FluentToggleCheckBoxStyle` 开关：`最小化主窗口时自动切换为迷你悬浮窗`；
     - 辅助说明文案 + 右侧 `GlassSecondaryButtonStyle` 按钮：`重置默认位置`；
   - 支持打开快照、预览重置归位、取消零落盘回滚与 `Save_Click` 单次 `_persistence.UpdateAsync` 原子落盘。

### 7.2 持久化字段与主题资源扩展

- **`AppSettings`（`%LocalAppData%\D-player\settings.json`）向后兼容增量字段**：
  - `public bool MiniPlayerAutoOpenOnMinimize { get; init; } = false;`
  - `public double? MiniPlayerLeft { get; init; }`
  - `public double? MiniPlayerTop { get; init; }`
  - 旧版 `settings.json` 缺省读取时自动落入“最小化不自动弹出、右上角默认位置”，并同步覆盖 `JsonContractParityTests`。
- **双色板镜像画刷（`DarkTwilight.xaml` & `LightFrost.xaml`）与矢量图标（`Icons.xaml`）**：
  - 两套色板同步新增 5 个迷你窗专用画刷键：`MiniPlayerSurfaceBackground`（渐变半透琉璃底）、`MiniPlayerBorderBrush`、`MiniPlayerOuterShadowBrush`、`MiniPlayerInnerShadowBrush`、`MiniPlayerHudBackground`（通过 `ThemePaletteParityTests`）；
  - `Themes/Icons.xaml` 新增 `Icon.MiniPlayer`（窗口右下内嵌画中画微窗描边图标）与 `Icon.ExpandWindow`（对角双向展开箭头图标）。

## 8. 留给实现者的自由度

- `Icon.MiniPlayer` 与 `Icon.ExpandWindow` 的具体 24×24 描边几何坐标，以及深浅两套色板中 5 个 `MiniPlayer*` 画刷的精确不透明度微调（需在亮白网页与深色背景下均保持清晰层次）。
- 迷你悬浮窗内紧凑进度 `Slider` 的自定义 `ControlTemplate` 轨道粗细（例如常态 `3.5 DIP`、悬停 `5.5 DIP` 圆角滑轨与微缩圆点 Thumb）及无封面占位卡片的细节排布。
- 单击封面拖拽整窗与双击封面还原主窗口之间的手势消抖实现细节（如在第二次点击 `e.ClickCount == 2` 时释放捕获、放弃位移并立即执行还原）。
- 单元测试与 XAML/源码契约测试的具体文件拆分（需完整覆盖 `MiniPlayerLayoutPolicy`、`MiniPlayerSessionController` 全接力路径与回滚、`AppSettings` JSON 源生成契约、`WindowShortcutResolver`/`Catalog`、`ThemePaletteParityTests`，以及 `MiniPlayerWindow` `ShowActivated="False"` / 零 `DropShadowEffect` / 命名空间零环路 / `TitleBar` `ShowMiniMode` 默认关闭保护等契约）。
