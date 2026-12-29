# Phase 46 验收记录（琉璃迷你悬浮窗 Mini Floating Player · Core + WPF，2026-12-29）

- **日期**：2026-12-29
- **分支**：`feat/phase46-mini-player`（基线 `master` @ `952039a`，提交 `aa278e1` → `46807d9`）
- **范围（Tasks 1–5，共计 34 个代码/测试/资源文件变更，+3573 / -10 行）**：
  - **纯托管核心模型、互斥接力状态机、三方联动、快捷键与双主题令牌（`aa278e1`）**：
    - `D-player.Core/Models/MiniPlayerModels.cs` 新增 `MiniPlayerLayoutPolicy`：可视胶囊 `CardWidth = 348.0`、`CardHeight = 88.0`（DIP），外层柔影留白 `ShadowMarginDip = 10.0` → 浮窗外框固定 `WindowWidth = 368.0`、`WindowHeight = 108.0`（DIP），主屏工作区右上角默认安全留白 `TopRightWorkAreaMarginDip = 16.0`（可视卡片距右上边缘 `26 DIP`），滚轮音量步进 `WheelVolumeStep = 0.05f`（`±5%`），音量胶囊停留 `VolumeHudVisibleMs = 950`；提供多屏虚拟桌面防越界钳制纯函数 `ResolveBounds`（`null` / `NaN` / `Infinity` 自动回落主屏工作区右上角，副屏拔出或越界坐标严格夹紧于 `VirtualScreen` 内，合法负坐标副屏原样保留）及 `FormatTrackTitle` / `FormatTrackSubtitle` / `FormatTime` 纯函数格式化。
    - `D-player.Core/Configuration/AppSettings.cs` 追加 3 个向后兼容持久化字段：`MiniPlayerAutoOpenOnMinimize`（默认 `false`）、`MiniPlayerLeft` / `MiniPlayerTop`（默认 `null`）；迷你模式打开态 `IsOpen` 保持纯会话态不落盘（重启应用默认正常打开主窗口）。
    - `D-player.Core/ViewModels/MiniPlayerSessionController.cs` 与 `MainViewModel.MiniPlayer.cs`（保持 `MainViewModel.cs` `573` LOC ≤ `585`）提供无 WPF 依赖、无后台计时器的互斥接力会话状态机（`EnterMiniMode`、`NotifyMainWindowMinimized`、`NotifyMainWindowRestored`、`ExitMiniModeAndRestoreMainWindow`、`DismissMiniWindow`、`ToggleMiniMode`、`UpdateSavedPosition` 及设置弹窗实时预览/回滚快照 `MiniPlayerDialogSnapshot`）；`MainViewModel` 新增 `IsMainWindowBackgrounded`，将桌面歌词的沉浸页抑制条件升级为三方联动 `NowPlayingSession.IsOpen && !IsMainWindowBackgrounded && !MiniPlayer.IsOpen`（沉浸播放页打开期间最小化主窗或切入迷你窗时自动解除桌面歌词抑制，使迷你悬浮窗与双行桌面歌词同屏共存；主窗还原回沉浸播放页时重新恢复抑制）。
    - `D-player.Core/Models/WindowShortcutAction.cs` 扩展 `Ctrl+Shift+M`（`EnterMiniPlayer`，在文本输入框聚焦时仍响应，长按连发与模态/菜单阻塞时忽略，其余 `Shift`/`Alt` 组合键严格隔离以保护列表多选与系统热键），并同步注册至 `WindowShortcutCatalog`（「导航与列表」分组）。
    - `Themes/Icons.xaml` 新增 `Icon.MiniPlayer`、`Icon.ExpandWindow`（全集为 `42` 个 `Icon.*` Geometry + `1` 个 `IconPath` 样式，共 `43` 项资源键）；`Themes/Palettes/DarkTwilight.xaml` 与 `LightFrost.xaml` 对称新增 5 个迷你悬浮窗画刷令牌（`MiniPlayerSurfaceBackground`、`MiniPlayerBorderBrush`、`MiniPlayerOuterShadowBrush`、`MiniPlayerInnerShadowBrush`、`MiniPlayerHudBackground`，双色板各 `70` 项资源键，100% 镜像对齐）。
  - **A1 `348×88` 常驻三键琉璃胶囊浮窗与 Win32 无激活互操作（`d093a79`）**：
    - `Views/MiniPlayer/MiniPlayerWin32Interop.cs` 封装 `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`、`SetWindowPos(..., SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED)` 即时样式刷新、`WM_MOUSEACTIVATE (0x0021) → MA_NOACTIVATE (3)` 消息钩子（`ConditionalWeakTable` 生命周期跟踪）与 `GetCursorPos` 物理像素光标读取。
    - `Views/MiniPlayer/MiniPlayerWindow.xaml(.cs)`（严格隔离于独立命名空间 `DPlayer.Views.MiniPlayer`）实现无 `Owner`、`ShowInTaskbar="False"`、`ShowActivated="False"`、`Topmost="True"`、`AllowsTransparency="True"`、`Focusable="False"` 的 `368×108 DIP` 浮窗（内卡 `348×88 DIP`、`CornerRadius="16"`，内部所有按钮与滑块均设 `Focusable="False"`）：双层无位图柔影底框（零 `DropShadowEffect` / `BlurEffect` / `ClearTypeHint="Enabled"`）+ 双色板琉璃底面 + `AlbumAccentSampler.GetAmbientGlowBrush` 动态封面主色氛围光 + `AeroSheenOverlay` + `PointerRevealOverlay`；左侧 `60×60` 圆角封面（无封面回落音符矢量占位，悬停浮现展开提示，双击封面先取消拖拽捕获不触发 `UserPositionChanged` 并立即触发 `RestoreRequested`，单击按住支持全卡物理 DPI 平滑拖拽与 `VirtualScreen` 实时夹紧）；中部三行（加粗曲名 + `160 ms` 悬停渐显三枚 `21×21` 纯矢量微钮 `[桌面歌词开关 / 还原主窗口 / 收起 ×]`；`Artist · Album` 单行副标题；等宽时间读数 + `handledEventsToo: true` 单击轨道瞬跳与拖拽定位进度 `Slider`）；右侧常驻三键（`26×26` 上一首、`34×34` 紫罗兰琉璃宝石播放/暂停球、`26×26` 下一首）；全卡滚轮 `±5%` 步进调音与顶部居中胶囊音量 HUD（`950 ms` 自动淡出）；非宿主销毁时 `OnClosing` 拦截外部 `WM_CLOSE` 并转为 `DismissRequested`。
  - **主窗口标题栏与系统托盘入口（`cf44113`）**：`Views/Controls/TitleBar.xaml(.cs)` 新增依赖属性 `ShowMiniMode`（默认 `false`，确保 `SettingsDialog`、`EqualizerDialog`、`NewPlaylistDialog`、`ConfirmDialog`、`AddToPlaylistDialog`、`PromptDialog` 全部共用 `TitleBar` 的模态弹窗默认隐藏该按钮），在 `MinButton` 左侧放置 `MiniModeButton`（`Icon.MiniPlayer`，`WindowChrome.IsHitTestVisibleInChrome="True"`），仅 `Views/MainWindow.xaml` 显式声明 `ShowMiniMode="True"`；`Views/SystemTrayHost.cs`（`536` LOC ≤ `560`）在静音分隔线下方、桌面歌词上方新增 `迷你悬浮窗` 勾选菜单项（弹出时同步 `_vm.IsMiniPlayerOpen` 与 `!hasModal` 模态守卫）。
  - **设置页卡片、实时预览与回滚（`e8b9f4e`）**：新增 `Views/Dialogs/MiniPlayerSettingsSection.xaml(.cs)` 与分部文件 `SettingsDialog.MiniPlayer.cs`（保持 `SettingsDialog.xaml.cs` `417` LOC ≤ `430`），挂载至 `SettingsDialog`「常规（`PageGeneral`）」页 `DesktopLyricsSection` 下方（`最小化主窗口时自动切换为迷你悬浮窗` 开关 + `重置默认位置` 按钮），加载阶段抑制预览事件，修改/点击重置时即时预览生效，取消/关闭零落盘回滚打开前快照，点击保存随 `SettingsDialog` 单次 `_persistence.UpdateAsync` 原子写盘。
  - **浮窗宿主、互斥接力生命周期与 `F11` 真全屏最小化守卫（`46807d9`）**：新增 `Views/MiniPlayer/MiniPlayerWindowHost.cs`（仅接收基类 `Window` 宿主引用与回调委托，零反向 `using` 主视图/弹窗/控件/桌面歌词命名空间）与分部文件 `Views/MainWindow.MiniPlayer.cs`（保持 `MainWindow.xaml.cs` `572` LOC ≤ `575`）：启动零实例分配、首次打开惰性创建单例 `MiniPlayerWindow`（收起仅 `Hide()` 复用）；手动进入迷你模式时以 `_isProgrammaticMinimize` 守卫完整包裹 `CloseNowPlaying()` 与主窗最小化，防止从 `F11` 真全屏退出经过 `Normal`/`Maximized` 中间态时误触发 `NotifyMainWindowRestored()` 收起迷你窗；打通任务栏/托盘/单实例唤醒/输出设备报错还原主窗自动隐藏迷你窗、`CloseToTray` 静默隐藏到托盘不自动弹出迷你窗、`400 ms` 拖动坐标防抖刷盘、`SystemEvents.DisplaySettingsChanged` 显示器热插拔重钳制，以及真退出路径（严格位于 `CloseToTray` `Hide(); return;` 早退之后、`_vm.CleanupAsync()` 之前）确定性销毁浮窗无残留进程。
  - `D-player.WinUI/` 严格维持 **0 diff**。

---

## 1. 四大入口、互斥接力与三方联动契约

| 入口 / 机制 | 行为与参数 | 作用域 |
|---|---|---|
| `Ctrl+Shift+M` | 手动切入迷你悬浮窗并收起可见主窗口（文本输入框聚焦仍响应，长按连发与模态/菜单阻塞时忽略） | 主窗口（`WindowShortcutResolver`） |
| 主窗口标题栏 `MiniModeButton` | 位于 `MinButton` 左侧（`Icon.MiniPlayer`）；`TitleBar.ShowMiniMode` 默认 `false`，仅 `MainWindow` 显式开启，6 个模态弹窗全部隔离隐藏 | `TitleBar` / `MainWindow` |
| 系统托盘右键菜单 | `迷你悬浮窗` 勾选切换（未打开时切入迷你模式并收起主窗，已打开时仅收起迷你窗；存在模态弹窗时禁用） | `SystemTrayHost` |
| 设置 → 常规 → 迷你悬浮窗 | `最小化主窗口时自动切换为迷你悬浮窗`（默认关）+ `重置默认位置`（主屏工作区右上角），支持即时预览、取消回滚与原子保存 | `SettingsDialog` |
| 主窗 ↔ 迷你窗互斥接力 | 开启自动切换后点 `—` / 任务栏最小化主窗自动弹出迷你窗；`CloseToTray` 点主窗 `×` 静默入托盘不弹迷你窗；任务栏/托盘/单实例/输出报错还原主窗时立即隐藏迷你窗；点迷你窗 `×` 仅隐藏迷你窗 | `MiniPlayerSessionController` / `MiniPlayerWindowHost` |
| 沉浸播放页 · 迷你窗 · 桌面歌词三方联动 | 桌面歌词抑制条件为 `NowPlayingSession.IsOpen && !IsMainWindowBackgrounded && !MiniPlayer.IsOpen`；主窗后台化或迷你窗打开时自动解除沉浸页对桌面歌词的抑制，迷你窗与桌面歌词同屏协作 | `MainViewModel.MiniPlayer.cs` |
| A1 无激活琉璃胶囊与滚轮音量 HUD | `348×88` 可视卡片（外框 `368×108`），`ShowActivated="False"` + `WS_EX_TOOLWINDOW \| WS_EX_NOACTIVATE` + `MA_NOACTIVATE` 全程零抢焦点；双击 `60×60` 封面还原主窗，单击可拖窗；滚轮 `±5%` 调音淡入 `950 ms` 顶部音量胶囊 | `MiniPlayerWindow` / `MiniPlayerWin32Interop` |
| 无属主生命周期与多屏防越界 | 不设 `Owner`，关闭仅 `Hide()` 复用，拖拽经 `400 ms` 防抖夹紧落盘，显示器拓扑变化自动重钳制于 `VirtualScreen` 内，主窗真退出时显式刷盘并 `Close()` 销毁 | `MiniPlayerWindowHost` / `MainWindow` |

---

## 2. 门禁、测试与发布核对

| 项 | 方法 / 命令 | 实测结果（2026-12-29） |
|---|---|---|
| 门禁 1（Core+WPF+Tests 构建） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full`（Gate 1） | **0 个警告 / 0 个错误**（3.17 s） |
| 门禁 2（默认测试） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **1147 通过 / 0 失败 / 0 跳过**（4 s 835 ms；dll 4 s 583 ms） |
| 真实音频回归 | `dotnet test D-player.slnf -c Debug -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（14 s 418 ms；dll 14 s 181 ms） |
| 门禁 3（WinUI 编译与零改动） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full`（Gate 3） | **0 个警告 / 0 个错误**（14.81 s）；`git diff --stat 952039a..HEAD -- D-player.WinUI/` = **空（0 diff）** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | **0 警告 / 0 错误**；单文件产物 `D-player.exe` = **`30,498,172 B`**（`30.50 MB` / `29.09 MiB`，较 Phase 45 `30,447,996 B` 增 **`+50,176 B`** / `+49.0 KB`）；发布目录共 4 个文件（`appsettings.json`、`D-player.Core.pdb`、`D-player.exe`、`D-player.pdb`），**0 个 `.dll` / 0 个第三方原生 DLL** |
| 零新包 / 零新抑制 | `git diff 952039a..HEAD -- . ':!docs/'` 扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0 / 0** |
| Core 零 WPF / WinRT 依赖 | 扫描 `D-player.Core/**/*.cs`（排除 `obj`/`bin`） | **0 命中** |

- 全量测试口径：**1156 = 1147 默认 + 9 真实音频**。说明：Phase 45 基线为 `1123 + 9 = 1132`；**Phase 46 净增 +24 条默认测试**（`MiniPlayerModelsTests` +4、`MiniPlayerSessionControllerTests` +5、`MiniPlayerEntrypointsContractTests` +3、`MiniPlayerHostAndMainWindowContractTests` +4、`MiniPlayerSettingsXamlTests` +4、`MiniPlayerWindowContractTests` +3、`WindowShortcutResolverTests` +1，并扩充 `WindowShortcutCatalogTests`、`JsonContractParityTests` 与 `ThemePaletteParityTests`）。
- Release 单文件发布目录（`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish`）文件清单：
  - `D-player.exe`：`30,498,172 B`（`30.50 MB` / `29.09 MiB`）
  - `D-player.Core.pdb`：`388,904 B`
  - `D-player.pdb`：`266,944 B`
  - `appsettings.json`：`338 B`

---

## 3. 耦合审计核对

脚本：`pwsh -NoProfile -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 45 基线 | Phase 46 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`**（`DPlayer.Views.MiniPlayer` `in=1 out=4`，仅单向被 `DPlayer.Views` 引用，出边仅指向 `Converters` / `Models` / `ViewModels` / `Views.Theming`） |
| `M3 layer violations` | `0 violations` | **`0 violations`** |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 IPlaylistService / ISettingsPersistence / ITrackMetadataReader / ILibraryScannerService / ILibraryCache` | `2 / 2 / 2 / 3 / 2` | **`2 / 2 / 2 / 3 / 2`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`**（Top 7：`PlaylistsViewModel.cs` `588`、`PlayQueueDrawer.xaml.cs` `588`、`PlaylistViewModel.cs` `581`、`DesktopLyricsWindowHost.cs` `578`、`ReplayGainScanWorkerPool.cs` `575`、`MainViewModel.cs` `573`、`MainWindow.xaml.cs` `572`；另有 `SystemTrayHost.cs` `536`、`SettingsDialog.xaml.cs` `417`；Phase 46 最大新增 C# 文件为 `MiniPlayerWindow.xaml.cs` `365`、`MiniPlayerWindowHost.cs` `358`、`MiniPlayerSessionController.cs` `216`、`MiniPlayerWin32Interop.cs` `127`、`MiniPlayerModels.cs` `90`） |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

---

## 4. 已知边界与明确非目标

- **适用壳范围**：仅面向 Core + WPF 主壳；`D-player.WinUI` 维持冻结零改动。
- **固定胶囊形态与职责分工**：迷你悬浮窗采用固定 `348×88 DIP` A1 琉璃胶囊（支持全卡拖拽移动，不支持自由拉伸尺寸），不内嵌滚动歌词或下挂播放队列抽屉（桌面看词由 Phase 45 双行可穿透桌面歌词独立承担，队列管理回到主窗口完成），也不提供鼠标穿透锁定模式。
- **热键与会话边界**：`Ctrl+Shift+M` 为主窗口内快捷键（不注册系统级全局 `RegisterHotKey`，后台态可直接点击迷你窗按钮或经系统托盘菜单操控）；迷你窗开关态 `IsOpen` 为纯会话态，重启应用默认正常打开主窗口，仅 `MiniPlayerAutoOpenOnMinimize` 与 `MiniPlayerLeft` / `MiniPlayerTop` 落盘持久化。

---

## 5. 人工验收清单（Manual Acceptance Checklist）

- [ ] **四大入口、弹窗标题栏隔离与设置回滚**：分别通过主窗口标题栏右上角 `MiniModeButton`、`Ctrl+Shift+M` 与系统托盘右键菜单切入迷你悬浮窗，确认托盘勾选态同步；依次打开设置、均衡器、新建歌单与确认弹窗，确认模态弹窗标题栏右上角均不露出迷你窗按钮；在「设置 → 常规 → 迷你悬浮窗」修改自动切换开关并点击「重置默认位置」，确认预览归位至主屏右上角，点击「取消」后完整回滚原坐标与开关状态。
- [ ] **主窗 ↔ 迷你窗互斥接力与托盘分流**：开启「最小化主窗口时自动切换为迷你悬浮窗」后点击主窗 `—` 最小化，确认迷你窗自动置顶弹出；从任务栏图标、系统托盘「显示主窗口」/双击或迷你窗右上还原钮还原主窗，确认迷你窗立即自动隐藏无双播控同屏；点击迷你窗 `×`（或托盘取消勾选 `迷你悬浮窗`），确认仅收起迷你窗且主窗维持最小化/托盘隐藏而不退出；开启「关闭到托盘」后点主窗 `×`，确认静默收进托盘且不自动弹出迷你窗。
- [ ] **沉浸播放页 / `F11` 真全屏与桌面歌词三方联动**：同时开启桌面歌词并进入沉浸播放页（含 `F11` 真全屏），确认前台沉浸页下桌面歌词自动退让；此时按 `Ctrl+Shift+M` 或点最小化切入迷你模式，确认 `F11` 全屏安全退出不闪关迷你窗，且桌面歌词立即自动恢复与迷你悬浮窗同屏显示（点击迷你窗右上桌面歌词微钮可实时开关歌词）；还原主窗回到沉浸页时桌面歌词再次自动退让。
- [ ] **Win32 零抢焦点、封面双击还原与滚轮音量 HUD**：在前台编辑器或浏览器保持输入光标焦点时，点击迷你窗上一首/播放暂停/下一首、单击/拖拽进度条、开关桌面歌词以及滚动鼠标滚轮调节音量，确认全程不抢夺前台应用输入焦点，滚轮触发顶部居中音量胶囊并在 `950 ms` 后平滑淡出；切换不同封面曲目与深/浅双主题，确认封面动态主色氛围光与无位图双层柔影清晰通透；按住封面单击拖动可移动浮窗，双击 `60×60` 封面立即还原主窗且不误写偏移坐标。
- [ ] **多屏防越界与真退出清理**：拖动迷你悬浮窗至自定义位置后等待 `> 400 ms` 或退出重启，确认坐标准确持久化恢复（重启默认显示主窗，切入迷你模式后落在保存坐标），模拟越界坐标或更改分辨率后自动夹紧在可见屏幕内；在迷你窗打开或隐藏复用态下从主窗/托盘执行退出，确认进程干净结束无后台残留句柄。
