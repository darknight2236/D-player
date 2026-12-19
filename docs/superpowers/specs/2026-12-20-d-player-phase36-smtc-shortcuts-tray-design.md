# Phase 36 设计：Windows 系统媒体集成与桌面快捷/托盘操控（Core + WPF）

- 日期：2026-12-20
- 状态：已交付并验收（2026-12-20，见 [PHASE36-ACCEPTANCE.md](../../PHASE36-ACCEPTANCE.md)）
- 代码基线：`master` / `e10c0da`（Phase 35 ASIO 音频输出模式及底栏输出菜单点击不关闭打磨已合入；默认 517 + 真实音频 9 = 526 测；`D-player.WinUI` 壳继续冻结）
- 规格尺度：完整特性项目（Project）
- 关联：[Phase 35 验收](../../PHASE35-ACCEPTANCE.md) · [项目架构文档](../../PROJECT.md) · [架构耦合分析](../../COUPLING.md)

---

## 1. 背景与意图（Intent & Why）

截至 Phase 35，D-player 已建成完整的本地高解析度放音链路：实时热路径重写（Phase 30）、三态音频输出与直通（WASAPI Shared / WASAPI Exclusive / ASIO，Phase 31 / 32 / 35）、同规格采样级无缝播放（Phase 34），以及多碟归并音乐库（Phase 24–27 / 33）。

但在“把播放器留在后台边工作边听歌”这一日常高频桌面场景下，WPF 主壳仍存在三块明显空白：

1. **缺少 Windows 系统媒体集成（SMTC）**：未向 Windows `SystemMediaTransportControls` 注册媒体会话，切到其他窗口时键盘独立多媒体键与蓝牙/有线耳机线控无法操控 D-player，任务栏快捷面板、系统媒体浮层与锁屏界面也看不到当前曲目封面与控制卡片；
2. **窗口内快捷键过于稀薄**：[MainWindow.xaml.cs](../../../Views/MainWindow.xaml.cs) 目前仅支持 `Ctrl+F`（曲库搜索）与 `Ctrl+,`（打开设置），缺少最基础的 `Space` 播放/暂停、`←/→` 快退快进、`Ctrl+←/→` 上/下一首、`Ctrl+↑/↓` 音量微调与 `Ctrl+M` 静音切换；
3. **缺少系统托盘常驻与按需隐藏到托盘能力**：最小化或点击右上角 `×` 无法选择收进系统托盘继续后台无缝播放，也没有托盘悬停曲目提示和深色右键快控菜单。

本机 NuGet 缓存已就绪 `Microsoft.Windows.SDK.NET.Ref`（`10.0.19041.*`），且 [README.md](../../../README.md) 已将应用最低系统基线固定在 Windows 10 2004（build 19041）及以上。将 WPF 主壳工程对齐到 `net11.0-windows10.0.19041.0` 后，无需引入任何第三方 NuGet 包、也无需开启 `UseWindowsForms`，即可直接使用官方 CsWinRT `SystemMediaTransportControls` 强类型投影，并搭配纯 Win32 `Shell_NotifyIconW` 构建与深色主题完全一致的系统托盘。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）

- **Windows SMTC 系统媒体集成**：
  - WPF 主窗口通过 `SystemMediaTransportControls.As<WinRT.Interop.ISystemMediaTransportControlsInterop>().GetForWindow(hwnd)` 绑定窗口句柄，实时同步启用按钮态（`Play` / `Pause` / `Stop` / `Next` / `Previous`）、播放状态、曲目元数据（标题 / 艺术家 / 专辑）、内存流内嵌封面缩略图与节流时间轴（`TimelineProperties` + `PlaybackPositionChangeRequested` 拖动进度跳转）；
  - 全局原生响应硬件多媒体键与蓝牙/有线耳机按键，窗口在后台、最小化或隐藏到系统托盘期间均保持句柄存活与控制在线。
- **主窗口键盘快捷键与智能焦点避让**：
  - 聚焦主窗口时支持：`Space`（播放/暂停）、`←/→`（`±5 秒` 快退/快进）、`Ctrl+←/→`（上一首/下一首）、`Ctrl+↑/↓`（`±5%` 音量微调）、`Ctrl+M`（静音切换），保留 `Ctrl+F`（曲库内聚焦搜索）与 `Ctrl+,`（打开设置）；
  - 严格避让模态弹窗、打开的右键菜单/输出菜单、文本框与 IME 输入（含 `TextBox` 内 `Ctrl+←/→` 按词移动光标）、滑块焦点与按钮空格焦点；把裸 `↑/↓`、`Enter`、`Delete`、`Ctrl/Shift+Space` 原样留给列表控件，避免破坏现有浏览、重排与多选行为。
- **纯 Win32 系统托盘、单实例唤醒与可选「关闭到托盘」**：
  - 基于 `Shell_NotifyIconW` + `HwndSource.AddHook` + 代码矢量渲染的 DPI 自适应深紫音符 `HICON`（同步设为 `MainWindow.Icon`，统一托盘、任务栏与 `Alt+Tab` 图标；SMTC 卡片展示内嵌封面缩略图，非打包应用卡片左上角应用徽标维持 OS 默认 best-effort，不新增二进制 `.ico` 资源或安装期 AUMID 注册）；
  - 悬停提示显示 `D-player — 艺术家 - 标题`（无曲目显示 `D-player`）；左键单击唤出并置顶激活主窗口（恢复隐藏/最小化前的 `Normal` 或 `Maximized` 状态；若存在可见模态子窗则直接置顶激活最顶层模态窗）；右键弹出与主界面同款深色样式的 WPF `ContextMenu`（`播放`/`暂停`、`上一首`、`下一首`、`静音` ｜ `显示主窗口`、`退出`）；监听 `TaskbarCreated` 消息在 Explorer 重启后自动重挂图标；
  - 在 [SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml)「通用」卡片新增 **「点击关闭按钮时最小化到系统托盘」** 复选框（`AppSettings.CloseToTray`，默认 `false`）；
  - 配套按数据目录隔离的轻量单实例唤醒（`App.xaml.cs`）：窗口隐藏到托盘后，用户再次双击启动 `D-player.exe` 时自动唤出已有实例主窗口并立即退出新进程，避免双进程竞争读写 JSON 或冲突抢占 WASAPI 独占 / ASIO 硬件。
- **Core 统一传输编排与高可测性**：
  - 在 `D-player.Core` 收口统一的播放传输动作、纯函数快捷键决策器与托盘提示词格式化器，使本次新增的**窗口快捷键、SMTC 与托盘右键菜单**三处入口复用与底栏相同的底层 `PlayerViewModel` / `PlaylistsViewModel` 语义（保持既有 `PlayerBar` 按钮命令绑定与 `PlayerBar.xaml.cs` 590 行零改动），并由默认 xUnit 门禁 2 确定性覆盖。

### 2.2 非目标（Non-Goals）

- **不注册 `RegisterHotKey` 全局组合热键**：用户键盘具备独立多媒体键，后台全局控制统一由 SMTC 原生接管，避免与其他桌面软件/IDE 发生全局热键冲突。
- **不做可视化快捷键自定义/改键设置页**：采用固定且符合主流桌面播放器直觉的标准键位。
- **不新增「最小化按钮隐藏到托盘」独立开关**：标题栏最小化按钮保持标准 Windows 任务栏最小化语义，仅关闭按钮受 `CloseToTray` 控制，保持设置简洁无歧义。
- **不动 `D-player.WinUI` 冻结壳**：`D-player.WinUI/` 保持 0 文件改动，仅持续通过门禁 3 零警告编译校验。

### 2.3 反目标（Anti-Goals）

- **绝不开启 `<UseWindowsForms>true</UseWindowsForms>`**：避免 `Application`、`Button`、`TextBox`、`UserControl`、`KeyEventArgs` 等命名空间全面污染现有 WPF 视图，也杜绝浅灰传统系统菜单破坏深色 UI 一致性。
- **绝不向 `D-player.Core` 引入任何 WPF / WinRT / Win32 GUI 类型**：`D-player.Core` 维持 `net11.0-windows` 且 100% WPF-free / WinRT-free。
- **绝不在 30Hz `PositionChanged` 轮询热路径中逐帧刷新 SMTC 元数据或时间轴**：避免跨进程高频 RPC 冲击 `explorer.exe`。
- **绝不在最小化或隐藏到托盘状态下退出时将 `-32000` / `0` 等无效几何坐标写回 `settings.json`**；绝不在 Windows 注销/关机（`SessionEnding`）时拦截退出；真实退出时立即销毁托盘图标，绝不留“鼠标划过才消失”的幽灵图标。

---

## 3. 工程约束（Constraints）

- **TFM 与零新增依赖红线**：
  - [D-player.Core.csproj](../../../D-player.Core/D-player.Core.csproj) 与 [D-player.Tests.csproj](../../../Tests/D-player.Tests.csproj) 维持 `<TargetFramework>net11.0-windows</TargetFramework>`；
  - [D-player.csproj](../../../D-player.csproj) 升级为 `<TargetFramework>net11.0-windows10.0.19041.0</TargetFramework>`（与本机已缓存的 `Microsoft.Windows.SDK.NET.Ref` 及现有 Win10 2004 文档基线一致，**0 新增 `PackageReference`**）；
  - `D-player.WinUI/` 严格维持 **0 文件 diff**。
- **耦合审计与代码体量红线**：
  - `D-player.Core` 静态扫描 `System.Windows|PresentationFramework|ICollectionView|CollectionViewSource|Windows.Media` 须为 0 命中；
  - `tools/coupling-audit/Invoke-CouplingAudit.ps1`：`M2 = 0 cycles`、`M3 = 0 violations`（注意 `DPlayer.Services` 命名空间不得依赖 `DPlayer.ViewModels` 或 `DPlayer.Views`，因此面向 VM 的 WPF 桥接类置于 `Views/` 下 `DPlayer.Views` 命名空间）、`M4 IPlaybackService = 25 members`（零膨胀）、`M6 = none`（不向 `ServiceCollectionExtensions` 注册新 `I*` DI 接口）；
  - `M5 files >600 LOC`：所有新增与本次修改文件严格控制在 `< 600 LOC` 以内（`SettingsDialog.xaml.cs`、`PlayerViewModel.cs`、`MainViewModel.cs`、`MainWindow.xaml.cs` 及新增桥接文件均须 `< 600 LOC`）；
  - 全仓 `0` `#pragma warning disable` / `NoWarn`，`tools/verify-gates.ps1 -Full -Audio` 全绿（0 警告 0 错误）。

---

## 4. 候选方案与取舍（Approaches）

| 方案 | 核心架构 | 取舍与结论 |
|---|---|---|
| **方案一（选定）** | **Core 统一播放动作编排 + WPF 壳原生双桥接（`10.0.19041.0` CsWinRT SMTC + 纯 Win32 `Shell_NotifyIconW` 深色托盘）**：`D-player.Core` 保持 `net11.0-windows`，收口传输动作、快捷键决策器与托盘提示词格式化器；WPF 主壳 TFM 对齐 `net11.0-windows10.0.19041.0` 直接调用官方 CsWinRT SMTC，托盘用纯 Win32 `Shell_NotifyIconW` + 自绘 `HICON` + 深色 WPF `ContextMenu`。 | **采纳**：零第三方 NuGet 包、零 `UseWindowsForms` 命名空间污染；托盘菜单深色主题 100% 统一；Core 逻辑与边界可全量由 xUnit 覆盖；严格满足耦合审计 `M2/M3/M4/M5/M6` 红线。代价仅约 150–200 行干净的 Win32 托盘 P/Invoke 封装。 |
| 方案二（弃用） | **开启 `<UseWindowsForms>true</UseWindowsForms>` 复用 `NotifyIcon` + WPF 壳升级 `10.0.19041.0` 调 SMTC** | 弃用：在开启 `ImplicitUsings` 的 WPF 工程里引入 WinForms 会导致 `Application`/`Button`/`TextBox`/`UserControl`/`KeyEventArgs` 等大量类型二义性冲突，污染二十余个现有视图文件；且 WinForms 原生托盘菜单为浅灰系统外观，与深色主题割裂。 |
| 方案三（排除） | **保持 `D-player.csproj` 为字面 `net11.0-windows`，手写全套 WinRT SMTC COM 虚表 / `HSTRING` 互操作 + Win32 托盘** | 排除：手写多层 WinRT 接口与 `RandomAccessStream` 异步封面流 COM 虚表脆弱且难维护；项目最低系统基线和本机缓存本就已对齐 `10.0.19041.0`，无需重复造脆弱的 COM 轮子。 |

---

## 5. 已确认的交互决策（User-Decided）

- 阶段 36 选定**方向 2（Windows 系统媒体集成与桌面快捷/托盘操控）**，按 **方案一** 落地；
- 「点击关闭按钮时最小化到系统托盘」开关置于「设置 → 通用」卡片，**默认关闭**（`CloseToTray = false`，默认点右上角 `×` 依然直接退出应用）；
- 用户键盘具备独立多媒体键，后台全局控制直接走 **SMTC 原生硬件多媒体键 / 耳机按键**，不额外注册全局组合热键；
- 主窗口聚焦快捷键采用 `Space`、`←/→`（`±5 秒`）、`Ctrl+←/→`（上下首）、`Ctrl+↑/↓`（`±5%` 音量）、`Ctrl+M`（静音），并保留 `Ctrl+F` 与 `Ctrl+,`。

---

## 6. 默认工程细节（Builder Calls）

以下工程细节由设计侧预先拍板并明确接口契约，供实现计划直接落地（审阅时如有不同偏好可直接调整）：

### 6.1 配置持久化与设置弹窗联动

- **[AppSettings.cs](../../../D-player.Core/Configuration/AppSettings.cs)** & **[appsettings.json](../../../appsettings.json)**：
  - `AppSettings` 新增 `public bool CloseToTray { get; init; } = false;`；
  - `appsettings.json` 的 `"Player"` 节显式追加 `"CloseToTray": false`；
  - `DPlayerJsonContext` 自动源生成新属性，老版 `settings.json` 缺少该键时安全反序列化为 `false`。
- **[PlayerViewModel.cs](../../../D-player.Core/ViewModels/PlayerViewModel.cs)**（预计增至 ~475 LOC `< 600`）：
  - 新增 `[ObservableProperty] private bool _closeToTray;`；
  - 在 `Initialize()` 中读入 `CloseToTray = settings.CloseToTray;`（位于 `_isInitializing == true` 窗口内，不回写磁盘）；
  - 扩展 `ApplyDialogSettings(float volume, bool spectrumEnabled, double sensitivity, int colorTheme, double smoothing, bool closeToTray = false)`，在 `_suppressPersistence` 窗口内同步 `CloseToTray = closeToTray`（尾部可选默认值保持对既有 5 参测试与调用方的向后兼容）。
- **[SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml)** & **[SettingsDialog.xaml.cs](../../../Views/Dialogs/SettingsDialog.xaml.cs)**（预计增至 ~548 LOC `< 600`）：
  - 在顶部「通用」卡片的 `VolumeSlider` 下方新增：
    - `<CheckBox x:Name="CloseToTrayCheckBox" Content="点击关闭按钮时最小化到系统托盘" Foreground="{StaticResource ForegroundPrimary}" Margin="0,12,0,0"/>`
  - `OnLoaded` 读取 `CloseToTrayCheckBox.IsChecked = settings.CloseToTray;`；
  - `Save_Click` 捕获 `var closeToTray = CloseToTrayCheckBox.IsChecked ?? false;`，在 `_persistence.UpdateAsync` 中原子落盘 `CloseToTray = closeToTray`，并同步传给 `_playerViewModel?.ApplyDialogSettings(..., closeToTray)`；取消或直接关窗丢弃草稿、不改运行态。

### 6.2 Core 统一传输编排与纯函数快捷键/托盘辅助

- **`PlayerViewModel.SeekByOffset(TimeSpan delta)`**（位于 [PlayerViewModel.cs](../../../D-player.Core/ViewModels/PlayerViewModel.cs)）：
  - 守卫条件：`if (IsSeeking || CurrentTrack is null || Duration <= TimeSpan.Zero || !double.IsFinite(delta.TotalSeconds) || delta == TimeSpan.Zero) return;`（鼠标拖动进度条期间不与拖动争抢）；
  - 以当前 `Position` 为基准，将 `Position.Ticks + delta.Ticks` 钳制至 `[0L, Duration.Ticks]`（使用 `checked` 安全的饱和夹紧或 `double` 边界防极端值溢出）；
  - 同步写入 `Position = target;` 后调用 `_player.Seek(target);`——这样在 33ms 位置轮询间隔内快速连按多次 `→` / `←` 时，跳转量可以精确叠加（`+5s → +10s → +15s`），且 NSubstitute 单元测试与真实运行行为完全一致。
- **[MainViewModel.cs](../../../D-player.Core/ViewModels/MainViewModel.cs)**（预计增至 ~425 LOC `< 600`）统一传输门面：
  - 暴露步进常量：`public static readonly TimeSpan ShortcutSeekStep = TimeSpan.FromSeconds(5);`、`public const float ShortcutVolumeStep = 0.05f;`；
  - `private PlaylistViewModel? ResolveFallbackPlayPlaylist()`：优先取 `Playlists.ViewedPlaylist`（非空且 `Queue.Count > 0`），否则回落 `Playlists.CurrentPlaylist`（非空且 `Queue.Count > 0`，覆盖处于音乐库视图导致 `ViewedPlaylist == null` 但隐藏库播放队列已有曲目的场景）；均不满足时返回 `null`；
  - 可用性属性：
    - `public bool CanPlayOrPause => Player.CurrentTrack is not null || ResolveFallbackPlayPlaylist() is not null;`
    - `public bool CanPreviousTrack => Playlists.CurrentPlaylist?.PrevTrackCommand.CanExecute(null) == true;`
    - `public bool CanNextTrack => Playlists.CurrentPlaylist?.NextTrackCommand.CanExecute(null) == true;`
  - 统一动作方法（供快捷键、SMTC 与托盘右键菜单三处新增入口共用；既有 `PlayerBar.xaml` 播放键命令绑定与 `PlayerBar.xaml.cs` 保持 0 改动）：
    - `public void TogglePlayPause()`：有 `CurrentTrack` 时执行 `Player.PlayPauseCommand`；否则取 `ResolveFallbackPlayPlaylist()`——若 `PlayCurrentCommand.CanExecute(null)` 则执行之，否则若 `Queue.Count > 0` 则执行 `PlayTrackAtCommand.Execute(0)`（处理新导入曲目 `CurrentIndex == -1` 时的首播直觉）；
    - `public void PlayFromTransport()`：面向 SMTC 独立 `Play` 按钮的幂等起播——有 `CurrentTrack` 且 `Player.PlayState != PlayState.Playing` 时执行 `Player.PlayPauseCommand`（若已在 `Playing` 则 no-op，绝不误暂停）；无 `CurrentTrack` 时走与 `TogglePlayPause()` 相同的歌单回落起播；
    - `public void PauseFromTransport()`：仅当 `Player.PlayState == PlayState.Playing` 时调用 `_player.Pause()`（已暂停/已停止时幂等 no-op）；
    - `public void StopFromTransport()`：仅当 `Player.CurrentTrack is not null && Player.PlayState != PlayState.Stopped` 时调用 `_player.Stop()`；
    - `public void PreviousTrack()` / `public void NextTrack()`：校验 `Playlists.CurrentPlaylist` 对应命令 `CanExecute(null)` 后执行。
- **新建 `D-player.Core/Models/WindowShortcutAction.cs`**（`namespace DPlayer.Models`，`< 150 LOC`，纯函数零外部依赖）：
  - 强类型输入/输出模型：
    - `public enum ShortcutKey { Other, Space, Left, Right, Up, Down, M, F, Comma }`
    - `[Flags] public enum ShortcutModifiers { None = 0, Control = 1, Alt = 2, Shift = 4 }`
    - `public readonly record struct ShortcutFocusContext(bool IsBlockedByModalOrMenu, bool IsTextInputFocused, bool IsSliderFocused, bool IsSpaceConsumerFocused, bool IsLibraryViewActive, bool IsRepeat);`
    - `public enum WindowShortcutAction { None, TogglePlayPause, SeekBackward, SeekForward, PreviousTrack, NextTrack, VolumeUp, VolumeDown, ToggleMute, FocusLibrarySearch, OpenSettings }`
  - `WindowShortcutResolver.Resolve(ShortcutKey key, ShortcutModifiers modifiers, ShortcutFocusContext context)` 决策表：
    1. `context.IsBlockedByModalOrMenu == true` → 一律返回 `None`；
    2. 仅接受精确修饰键集合（含 `Alt` 或 `Shift`，或 `Ctrl+Space` 等非目标组合一律返回 `None`，确保 `ListBox` 的 `Ctrl+Space` / `Shift+Space` 扩展多选完全不受影响）；
    3. 按键映射与长按连发（`IsRepeat`）策略：
       - `Space`（无修饰）：`IsRepeat` 抑制；`IsTextInputFocused || IsSliderFocused || IsSpaceConsumerFocused` 时返回 `None`；否则 `TogglePlayPause`；
       - `Left` / `Right`（无修饰）：**允许 `IsRepeat` 连续快退/快进**；`IsTextInputFocused || IsSliderFocused` 时返回 `None`；否则 `SeekBackward` / `SeekForward`；
       - `Ctrl + Left` / `Ctrl + Right`：`IsRepeat` 抑制（防止长按连跳多首触发密集异步读标签）；`IsTextInputFocused` 时返回 `None`（**保留文本框标准 `Ctrl+←/→` 按词跳光标行为**）；否则 `PreviousTrack` / `NextTrack`；
       - `Ctrl + Up` / `Ctrl + Down`：**允许 `IsRepeat` 连续调节音量**；`IsTextInputFocused` 时返回 `None`；否则 `VolumeUp` / `VolumeDown`；
       - `Ctrl + M`：`IsRepeat` 抑制；`IsTextInputFocused` 时返回 `None`；否则 `ToggleMute`；
       - `Ctrl + F`：`IsRepeat` 抑制；仅 `IsLibraryViewActive == true` 时返回 `FocusLibrarySearch`（即使焦点已在搜索框也可重新全选/聚焦）；
       - `Ctrl + Comma`：`IsRepeat` 抑制；始终返回 `OpenSettings`（模态窗守卫已在第 1 条拦住重入）。
  - `TrayTooltipFormatter.Format(Track? currentTrack)`（同文件或独立 `D-player.Core/Models/TrayTooltipFormatter.cs`）：
    - `currentTrack is null` → `"D-player"`；
    - `!string.IsNullOrWhiteSpace(currentTrack.Artist)` → `"D-player — {Artist} - {Title}"`；否则 `"D-player — {Title}"`；
    - 安全截断上限 `MaxLength = 120` UTF-16 字符（超出时保留前缀 + `'…'`，若截断点恰好落在 UTF-16 高代理项 `char.IsHighSurrogate` 上则再退 1 位避免劈裂 Emoji/生僻字代理对），严格保证长度 `< 128` 适配 Win32 `NOTIFYICONDATAW.szTip[128]`。

### 6.3 Windows SMTC 桥接器（新建 `Views/WindowsSmtcBridge.cs`，`internal sealed`，`< 280 LOC`）

- **归属层与初始化**：
  - 置于 `Views/`（`namespace DPlayer.Views`），不向 Core DI 容器注册接口（`M2 = 0`、`M3 = 0`、`M6 = none`）；
  - 由 `MainWindow.OnSourceInitialized` 在主窗口 `HWND` 就绪后创建，传入 `hwnd`、`_vm` 与 `Dispatcher`；
  - 通过 `Windows.Media.SystemMediaTransportControlsInterop.GetForWindow(hwnd)`（CsWinRT 对 `ISystemMediaTransportControlsInterop` 的公开静态封装）获取实例；整体初始化包在 `try/catch` 内，若运行环境禁用了系统媒体会话服务则记录 `Trace.TraceWarning` 并优雅降级为 no-op，绝不阻断播放器启动。
- **跨线程安全与按钮命令响应**：
  - WinRT `ButtonPressed` 与 `PlaybackPositionChangeRequested` 回调运行在后台 MTA 线程，必须通过 `_dispatcher.BeginInvoke(...)` 封送回 WPF UI 线程，并在回调开头检查 `_disposed`；
  - 按钮映射：`Play → _vm.PlayFromTransport()`、`Pause → _vm.PauseFromTransport()`、`Stop → _vm.StopFromTransport()`、`Next → _vm.NextTrack()`、`Previous → _vm.PreviousTrack()`；
  - `PlaybackPositionChangeRequested`：当 `_vm.Player.CurrentTrack is not null && _vm.Player.Duration > TimeSpan.Zero` 时，计算合法目标位置并调用 `SeekCompleted` / 统一 `SeekTo(TimeSpan)`（或通过 `PlayerViewModel.SeekByOffset` 同级的 `PlayerViewModel.SeekTo(TimeSpan position)` 钳制至 `[0, Duration]` 后跳转），使 Windows 11 快捷面板里的进度条拖动也能直接驱动 D-player。
- **状态与按钮使能同步**：
  - 订阅 `_vm.Player.PropertyChanged`、`_vm.Playlists.PropertyChanged`（`CurrentPlaylistId`、`ViewedPlaylist`）、`_vm.Playlists.StateChanged`，并动态挂接/解挂当前活跃与查看歌单 `NextTrackCommand` / `PrevTrackCommand` / `PlayCurrentCommand` 的 `CanExecuteChanged`（切歌单或释放时严格解挂旧订阅，杜绝泄漏）；
  - 按钮使能：`IsPlayEnabled = _vm.CanPlayOrPause`、`IsPauseEnabled = _vm.Player.CurrentTrack is not null`、`IsStopEnabled = _vm.Player.CurrentTrack is not null`、`IsPreviousEnabled = _vm.CanPreviousTrack`、`IsNextEnabled = _vm.CanNextTrack`（只要已加载曲目就同时保持 `IsPlayEnabled = true` 与 `IsPauseEnabled = true`，避免部分硬件 `Play/Pause` 组合键在暂停或播放单边被系统吞掉）；
  - `PlaybackStatus`：`CurrentTrack is null` 时若 `CanPlayOrPause` 为 `true` 则设 `MediaPlaybackStatus.Stopped`（保持会话对硬件播放键可见可唤醒），否则 `MediaPlaybackStatus.Closed`；有 `CurrentTrack` 时按 `Playing / Paused / Stopped` 一一映射。
- **元数据、封面缩略图与节流时间轴**：
  - **仅在 `CurrentTrack` 或 `AlbumArtBytes` 引用变更时**更新 `DisplayUpdater`（版本计数 `_metadataVersion` 防异步竞态）；
  - 有封面字节时写入 `Windows.Storage.Streams.InMemoryRandomAccessStream`（`Seek(0)` 后交由 `RandomAccessStreamReference.CreateFromStream`），调用 `DisplayUpdater.Update()`；保存当前流引用，在下一次换封面或 `Dispose()` 时安全释放旧流（避免流过早释放导致系统读不到图或长期驻留泄漏）；
  - **时间轴节流**：仅在曲目切换、总时长变更、`PlayState` 切换，或进度发生非连续跳变（实测位置与按本地时钟外推位置偏差 `>= 1.5s`，如 Seek）时调用 `UpdateTimelineProperties`，绝不在 30Hz 稳态播放中高频推送；
  - `Dispose()`：幂等解绑所有 VM 与 SMTC 事件、置 `IsEnabled = false`、`PlaybackStatus = Closed`、`DisplayUpdater.ClearAll()` + `Update()`，释放最后持有的 `InMemoryRandomAccessStream`。

### 6.4 纯 Win32 系统托盘宿主（新建 `Views/SystemTrayHost.cs`，`internal sealed`，`< 330 LOC`）

- **纯 Win32 `Shell_NotifyIconW` 集成**：
  - 复用 `MainWindow` 的 `HWND` 与 `HwndSource.AddHook(WndProc)`，零额外隐藏窗口、零 WinForms、零第三方依赖；
  - 自定义回调消息 `WmTrayCallback = 0x8000 + 0x36`（`WM_APP + 0x36`），并通过 `RegisterWindowMessageW("TaskbarCreated")` 监听资源管理器重启事件，收到后自动重新 `NIM_ADD` 恢复托盘图标；
  - `NOTIFYICONDATAW` 使用 `CharSet = CharSet.Unicode` 与显式 `cbSize = Marshal.SizeOf<NotifyIconData>()`，托盘提示词由 `TrayTooltipFormatter.Format(_vm.Player.CurrentTrack)` 生成并去重，仅文本变化时发 `NIM_MODIFY`（`NIF_TIP`）。
- **DPI 自适应深紫矢量图标生成（托盘 + 任务栏统一图标）**：
  - 按当前窗口 DPI（`VisualTreeHelper.GetDpi(window)`，基准 `16px × dpiScale` 钳制至 `[16, 64]`）用 WPF `DrawingVisual` + `RenderTargetBitmap` 绘制深紫圆角底（`#7C3AED`）叠加白色 `Icon.MusicNote` 矢量路径（取自 `Application.Current.TryFindResource("Icon.MusicNote")`，缺省有内置几何兜底）；
  - 将 32-bpp BGRA 像素写入 Win32 `CreateDIBSection` + 单色掩码位图并通过 `CreateIconIndirect` 生成 `HICON`（释放中间 `HBITMAP`），同时将一份 `64×64` 冻结 `BitmapSource` 赋给 `MainWindow.Icon`（当其为 `null` 时），使托盘、任务栏与 `Alt+Tab` 窗口切换显示统一的 D-player 深紫音符图标（非打包 `WinExe` 的 SMTC 卡片头部小徽标维持 OS 默认 best-effort，卡片主图由 §6.3 `DisplayUpdater.Thumbnail` 稳定提供内嵌专辑封面，不引入二进制 `.ico` 资产或 AUMID 注册）；`Dispose()` 时执行 `Shell_NotifyIconW(NIM_DELETE)` 与 `DestroyIcon`。
- **交互与深色右键菜单（含模态子窗防重入守卫）**：
  - 左键单击（`WM_LBUTTONUP`）：调用 `MainWindow.RestoreFromTray()` 唤出主窗口；若当前存在可见模态子窗（`SettingsDialog`、`EqualizerDialog`、`ConfirmDialog` 等），则同步置顶激活最顶层可见模态子窗；
  - 右键单击（`WM_RBUTTONUP` / `WM_CONTEXTMENU`）：先调用 `SetForegroundWindow(_hwnd)`，再打开复用 D-player 深色菜单样式的 WPF `ContextMenu`（`Placement = PlacementMode.MousePoint`，圆角 `#252538` 背景 + `#363652` 悬浮高亮，无白色系统边栏），打开前即时刷新 6 项菜单状态；**当 `MainWindow.HasOpenModalChild == true`（包含 `SettingsDialog` 正在打开原生 ASIO 控制面板锁定关闭期间）时，传输 4 项与「退出」统一禁用（`IsEnabled = false`），仅保留「显示主窗口」可用**，防止强行关闭打断未保存设置或触发关闭取消导致托盘提前销毁：
    1. `播放` / `暂停`（按 `PlayState == Playing` 切换文案，`IsEnabled = !hasModal && _vm.CanPlayOrPause`）→ `_vm.TogglePlayPause()`
    2. `上一首`（`IsEnabled = !hasModal && _vm.CanPreviousTrack`）→ `_vm.PreviousTrack()`
    3. `下一首`（`IsEnabled = !hasModal && _vm.CanNextTrack`）→ `_vm.NextTrack()`
    4. `静音`（勾选态绑定 `Player.IsMuted`，显示统一勾标，`IsEnabled = !hasModal`）→ `_vm.Player.ToggleMuteCommand.Execute(null)`
    5. `Separator`
    6. `显示主窗口` → `_restoreWindow()`
    7. `退出`（`IsEnabled = !hasModal`）→ `_requestExit()`
  - 菜单 `Closed` 时发送 `PostMessageW(_hwnd, WM_NULL, 0, 0)`，确保点击桌面或任务栏任意空白处一次即干净收起。

### 6.5 主窗口生命周期、底栏防隐形焦点陷阱、输出错误唤出与单实例唤醒

- **[PlayerBar.xaml](../../../Views/Controls/PlayerBar.xaml) 取消鼠标控件隐形焦点残留（`PlayerBar.xaml.cs` 保持 0 diff / 590 LOC）**：
  - [Controls.xaml](../../../Themes/Controls.xaml) 对 `Button` 与 `Slider` 隐式设置了 `FocusVisualStyle="{x:Null}"`，且 `SeekBar` 为 `Mode=OneWay` 无键盘 Seek 逻辑；若保留默认 `Focusable="True"`，鼠标点击一次进度条或底栏按钮后键盘焦点会不可见地滞留在其上，导致随后按 `Space` 误点上次按过的按钮，或按 `←/→` 既被 `IsSliderFocused` 拦截又无法真正跳转。
  - 因此在 `Views/Controls/PlayerBar.xaml` 中为 `SeekBar`、`VolumeSlider`、`PopupVolumeSlider` 以及底栏 8 个传输/功能 `Button` 显式加上 `Focusable="False"`（纯 XAML 属性改动，不影响鼠标单击/拖拽/滚轮/弹出菜单，且 `PlayerBar.xaml.cs` 维持 590 LOC 零改动）；同时 `WindowShortcutResolver` 中的 `IsSliderFocused` 与 `IsSpaceConsumerFocused` 守卫继续保留，保护窗口内其余可聚焦控件（如工具栏按钮、下拉框等）的键盘无障碍操作。
- **[MainWindow.xaml](../../../Views/MainWindow.xaml)** & **[MainWindow.xaml.cs](../../../Views/MainWindow.xaml.cs)**（预计增至 ~395 LOC `< 600`）：
  - 将 `KeyDown="MainWindow_KeyDown"` 改为隧道事件 `PreviewKeyDown="MainWindow_PreviewKeyDown"`（防止 `ListBox` / `ScrollViewer` 类处理器在冒泡前吞掉裸 `Space` 与 `←/→`）；
  - 定义只读状态 `internal bool HasOpenModalChild => !IsEnabled || OwnedWindows.OfType<Window>().Any(w => w.IsVisible);`；
  - `MainWindow_PreviewKeyDown` 构建 `ShortcutFocusContext`：
    - `IsBlockedByModalOrMenu`：`HasOpenModalChild || _isClosing || IsMenuActive(focused, Mouse.Captured)`（通过 `VisualTreeHelpers.FindAncestor<MenuBase>` 直接检测 `Keyboard.FocusedElement` 或 `Mouse.Captured` 是否位于任意打开的 `ContextMenu` / `MenuBase` 内，无需在 `PlayerBar.xaml.cs` 新增公开状态属性）；
    - 若 `e.Key == Key.ImeProcessed || e.Key == Key.System` 直接返回不处理；
    - 通过 `VisualTreeHelpers.FindAncestor<T>`（兼容 `ContentElement` / `Run`）分别判定 `IsTextInputFocused`（`TextBoxBase` / `PasswordBox` / `ComboBox { IsEditable: true }`）、`IsSliderFocused`（`Slider`）与 `IsSpaceConsumerFocused`（`ButtonBase` / `ComboBox` / `MenuItem`）；
    - 调用 `WindowShortcutResolver.Resolve(...)`，命中非 `None` 时执行对应动作并置 `e.Handled = true`。
  - **隐藏到托盘期间触发 `OutputDeviceError` 的处理（`HandleOutputDeviceError`）**：
    - 在 `ConfirmDialog.ShowInfo(this, "音频输出", message)` 之前检查 `if (!IsVisible) RestoreFromTray();`——既杜绝以隐藏主窗为 `Owner` 弹无任务栏模态框陷入 `WS_DISABLED` 僵死循环，又忠实延续 Phase 31/32/35「绝不静默吞掉输出错误」原则（例如在后台按多媒体播放键但所选 USB DAC 断电时，立即唤出主窗并弹窗提示原因）。
  - **窗口几何、模态子窗激活与关闭/退出分流**：
    - 维护 `_lastNormalBounds`（在构造恢复后初始化，并在 `LocationChanged` / `SizeChanged` 中仅当 `WindowState == WindowState.Normal && IsVisible && ActualWidth >= MinWidth && ActualHeight >= MinHeight` 时刷新）与 `_lastNonMinimizedState`（`StateChanged` 时只要 `WindowState != WindowState.Minimized` 即记录为 `Normal` 或 `Maximized`）；
    - `RestoreFromTray()`：若 `!IsVisible` 则 `Show()`；若 `WindowState == WindowState.Minimized` 则恢复 `WindowState = _lastNonMinimizedState`；随后检查 `var activeModal = OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible);`——存在可见模态子窗时激活 `activeModal.Activate()`，否则激活主窗口 `Activate()`（必要时短脉冲 `Topmost` 确保跨进程唤出置顶，绝不长期残留 `Topmost = true`）；
    - `RequestExit()`：若 `HasOpenModalChild == true`，仅调用 `RestoreFromTray()` 将当前模态窗带到前台并返回，**不置 `_exitRequested`**；否则置 `_exitRequested = true; Close();`；
    - 订阅 `Application.Current.SessionEnding` 置 `_exitRequested = true`（释放时退订），确保系统关机/注销不被 `CloseToTray` 阻拦；
    - `Window_Closing` 分流：
      1. `_cleanupCompleted == true` → 放行；
      2. `!_exitRequested && !_isClosing && _vm.Player.CloseToTray` → `e.Cancel = true;` → `_vm.Player.SaveLastPlayedState()` → `Hide()`（窗口失活自动触发 `PlayerBar` 既有的 `Deactivated` 监听关闭所有悬浮窗与输出菜单；窗口 `HWND`、SMTC、托盘图标与正在播放的音频流全部维持在线不断流）→ 返回；
      3. 真实退出路径（`_exitRequested == true` 或 `CloseToTray == false`）：先进入既有的 `e.Cancel = true; if (_isClosing) return; _isClosing = true;` 不可逆清理段，**在此不可逆段内**立即释放 `_trayHost?.Dispose()` 与 `_smtcBridge?.Dispose()`（既保证零幽灵托盘图标，又避免因模态窗取消关闭而过早销毁托盘），将 `_lastNormalBounds`（而非可能为 `-32000` 的隐藏/最小化实时 `Left/Top/ActualHeight`）落盘，再等待 `_vm.CleanupAsync()` 完成 `cancel-and-close`。
- **[App.xaml.cs](../../../App.xaml.cs) 按数据目录隔离的轻量单实例唤醒**：
  - 在 `App.OnStartup` 构造 `dataPaths` 之后、初始化 DI 容器与打开 JSON/音频前，按规范化 `dataPaths.Directory` 的确定性 SHA-256 前缀（16 位十六进制）创建命名 `Mutex`（`Local\DPlayer.SingleInstance.<hash>`）并登记跨进程激活消息 `RegisterWindowMessageW("DPlayer.Activate.<hash>")`；
  - 若 `createdNew == false`（已有同数据目录实例正在运行，例如已隐藏在系统托盘中），立即调用 `PostMessageW(HWND_BROADCAST, activateMsg, 0, 0)` 唤醒已有实例并调用 `Shutdown()` 退出（零 JSON 并发写入冲突、零 WASAPI 独占 / ASIO 硬件抢占冲突）；
  - 首个运行实例将 `activateMsg` 传入 `MainWindow` / `SystemTrayHost` 的 `HwndSource` 钩子，收到该消息时调用 `RestoreFromTray()` 唤出已有主窗；`App.OnExit` 安全释放 `Mutex`。按 `dataPaths.Directory` 分桶可确保 `D-player` WPF、`D-player-winui` 及隔离测试数据目录互不干扰。

### 6.6 留给实现者决定的微调空间（Left to the Builder）

- `SettingsDialog.xaml` 高度（当前 `660`）在增加一行复选框后是否微调，或在现有 `ScrollViewer` 内自然排布（优先保持既有 `660` 不挤压底部按钮栏）；
- `WindowsSmtcBridge` 内部是直接封装还是拆出一个 `internal interface ISmtcBackend` 供辅助单元测试；
- `PlayerViewModel.SeekTo(TimeSpan)` 命名与 `SeekByOffset(TimeSpan)` 复用同一份钳制私有辅助的组织方式。

---

## 7. 测试与验收计划（Testing & Verification Plan）

### 7.1 自动化单元测试（默认门禁 2，预计新增 25–30 条确定性用例）

1. **`Tests/Models/WindowShortcutResolverTests.cs`**：
   - 全键位映射矩阵（`Space`、`←/→`、`Ctrl+←/→`、`Ctrl+↑/↓`、`Ctrl+M`、`Ctrl+F`、`Ctrl+,`）；
   - `IsRepeat == true` 连发过滤：`←/→` 与 `Ctrl+↑/↓` 放行，其余 6 类动作全部抑制返回 `None`；
   - 修饰键防误触：`Alt+*`、`Shift+*`、`Ctrl+Space`、`Shift+Space` 全部返回 `None`；
   - 焦点避让矩阵：`IsBlockedByModalOrMenu` 全阻断；`IsTextInputFocused` 仅放行 `Ctrl+F`（曲库视图）与 `Ctrl+,` 且明确阻断 `Space` / `←/→` / `Ctrl+←/→` / `Ctrl+↑/↓` / `Ctrl+M`；`IsSliderFocused` 阻断 `Space` 与裸 `←/→` 但放行 `Ctrl+*`；`IsSpaceConsumerFocused` 仅阻断裸 `Space`；`ListBoxItem` 普通焦点放行 `Space` 与 `←/→`。
2. **`Tests/Models/TrayTooltipFormatterTests.cs`**：
   - `null` 曲目、有艺术家、无/空白艺术家、超长中英文截断、末尾高代理项 Emoji 不劈裂及最终长度恒 `< 128`。
3. **`Tests/ViewModels/PlayerViewModelShortcutAndSettingsTests.cs`** / **`MainViewModelTransportTests.cs`**：
   - `PlayerViewModel.SeekByOffset`：`+5s` / `-5s` 步进、下限 `0` 与上限 `Duration` 钳制、同帧连按两次累加 `+10s`、`IsSeeking == true` 跳过、无曲目与 `Duration == Zero` 跳过、`NaN`/`Infinity` 跳过；
   - `PlayerViewModel.CloseToTray`：默认 `false`、`settings.json` JSON 往返持久化、`ApplyDialogSettings` 同步不触发冗余写盘；
   - `MainViewModel` 统一传输动作：`TogglePlayPause`（播放中暂停、暂停中恢复、无曲时优先 `ViewedPlaylist` 回落、`IsLibraryViewActive` 下 `ViewedPlaylist == null` 回落 `CurrentPlaylist`、`CurrentIndex == -1` 回落首曲 `0`、全空队列安全 no-op）、`PlayFromTransport` / `PauseFromTransport` / `StopFromTransport` 幂等性、`PreviousTrack` / `NextTrack` 边界。

### 7.2 门禁与耦合审计

- `powershell -File tools/verify-gates.ps1 -Full -Audio`：门禁 1（`D-player.slnf`）0 警告 0 错误、门禁 2（默认单测）全部通过、真实音频测试（`Category=AudioDevice`）9/9 全部通过、门禁 3（`D-player.WinUI.csproj`）0 警告 0 错误；
- `powershell -File tools/coupling-audit/Invoke-CouplingAudit.ps1`：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 所有改动与新增文件 `< 600 LOC`、`M6 = none`；
- 静态扫描 `D-player.Core/` 确认 0 WPF / WinRT 引用；`git diff --name-only` 确认 `D-player.WinUI/` 为 **0 文件改动**。

### 7.3 实机 GUI + 系统 SMTC 会话走查（三份用户数据备份并按 SHA-256 100% 还原）

1. **SMTC 真实会话与硬件语义验证**：启动 WPF 应用加载带封面音轨并播放，通过 Windows `GlobalSystemMediaTransportControlsSessionManager` 实测检出 D-player 会话，验证 `Title` / `Artist` / `AlbumTitle`、`Thumbnail != null` 与 `PlaybackStatus == Playing`，并经系统会话接口下发 `TryPauseAsync` / `TryPlayAsync` / `TrySkipNextAsync` 验证应用真实暂停、恢复与切歌；
2. **主窗口快捷键与焦点避让实机验证**：在主窗口聚焦列表状态下依次验证 `Space` 切换播放/暂停、`→` / `←` 前后跳 `5 秒`、`Ctrl+↑` / `Ctrl+↓` 音量 `±5%`、`Ctrl+M` 静音、`Ctrl+→` / `Ctrl+←` 切歌；鼠标点一次底栏 `SeekBar` 与「下一首」按钮后再按 `Space` 与 `→`，验证无隐形焦点残留；切入音乐库 `Ctrl+F` 聚焦搜索框后输入空格与 `Ctrl+←`，验证绝不误暂停或误切歌；
3. **设置开关、隐藏到托盘不断流、单实例唤醒与干净退出验证**：打开 `SettingsDialog` 勾选「点击关闭按钮时最小化到系统托盘」并保存；点击主窗口标题栏 `×`，验证窗口隐藏（`IsVisible == false`）但进程存活且播放状态保持 `Playing`；隐藏状态下再次拉起第二个 `D-player.exe` 验证自动唤醒已有主窗口并立即退出新进程（仅 1 个进程存活）；再次隐藏后经托盘左键消息唤出并确认窗口恢复原尺寸与位置，最后经托盘右键菜单「退出」关闭应用，验证 `settings.json` 写入正常非负数窗口坐标、进程完全退出且无残留托盘图标；
4. 走查结束后按字节还原 `settings.json`、`queue.json`、`library-cache.json` 并校验三份文件 SHA-256 与走查前 100% 一致，确认 `LEFTOVER_PROCESSES=0`。
