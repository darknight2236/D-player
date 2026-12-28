# Phase 45 验收记录（悬浮双行可穿透桌面歌词 · Core + WPF，2026-12-29）

- **日期**：2026-12-29
- **分支**：`feat/phase45-desktop-lyrics`（基线 `master` @ `ddf5ffa`，提交 `a0998db` → `6786491`）
- **范围（Tasks 1–5 + 工具栏紧凑宽度修复，共计 36 文件变更，+4073 / -7 行）**：
  - **纯托管核心模型、双行解析器、会话状态机、快捷键与双主题令牌（`a0998db`）**：
    - `D-player.Core/Models/DesktopLyricsModels.cs` 新增 `RgbaColor`、`DesktopRect`、`PhysicalRect`（含 DPI 桥接区域 `IsPointInHoverZone`）、`DesktopLyricsSecondaryKind`、`DesktopLyricsSnapshot`、`DesktopLyricsPaletteOption`、`DesktopLyricsPaletteCatalog`（4 款晶透字色预设，默认 `TwilightCrystal`）、`DesktopLyricsLayoutPolicy`（字号 `20–40 px` 步进 `2`、默认 `28 px`；宽度 `420–1400 DIP`、默认 `760 DIP`；主屏底部居中距工作区底边 `48 DIP`；多屏虚拟桌面边界钳制；锁定态悬停延迟 `250 ms`）、`LockedHoverProbeState` 纯同步悬停状态机与 `DesktopLyricsLineResolver` 双行纯函数解析器（双语歌词优先显示译文，单语顺延下句预览并跳过空白间奏行，无同步歌词或未到首句前按标题/艺术家/专辑回落）。
    - `D-player.Core/Configuration/AppSettings.cs` 追加 7 个向后兼容字段：`DesktopLyricsEnabled`（默认 `false`）、`DesktopLyricsLocked`（默认 `false`）、`DesktopLyricsFontSize`（默认 `28`）、`DesktopLyricsPalette`（默认 `"TwilightCrystal"`）、`DesktopLyricsLeft` / `DesktopLyricsTop`（默认 `null`）、`DesktopLyricsWidth`（默认 `760.0`）。
    - `D-player.Core/ViewModels/DesktopLyricsSessionController.cs` 与 `MainViewModel.DesktopLyrics.cs` 提供无 WPF 依赖、无后台计时器的会话状态机（含设置预览/取消回滚快照 `DesktopLyricsDialogSnapshot`、位置重置通知 `BoundsResetRequested` 与异步静默持久化），并在 `MainViewModel.OnNowPlayingStateChanged` 中接线 `DesktopLyrics.SetSuppressedByNowPlaying(NowPlayingSession.IsOpen)` 实现与沉浸播放页严格互斥。
    - `D-player.Core/Models/WindowShortcutAction.cs` 扩展 `Ctrl+D`（`ToggleDesktopLyrics`，在文本输入框聚焦时仍可用，仅受长按重复与模态/菜单阻塞限制）。
    - `Themes/Icons.xaml` 新增 `Icon.DesktopLyrics`、`Icon.Lock`、`Icon.Unlock`（全集为 `40` 个 `Icon.*` Geometry + `1` 个 `IconPath` 样式，共 `41` 项资源键）；`DarkTwilight.xaml` / `LightFrost.xaml` 对称新增 5 个桌面歌词悬停壳层与工具栏画刷令牌（`DesktopLyricsHoverSurfaceBrush`、`DesktopLyricsHoverBorderBrush`、`DesktopLyricsToolbarBackground`、`DesktopLyricsToolbarBorderBrush`、`DesktopLyricsUnlockHoverBrush`）。
  - **底栏与系统托盘入口（`f3f8299`）**：`Views/Controls/PlayerBar.xaml` / `.xaml.cs` / `.Layout.cs` 在 `NowPlayingButton` 右侧新增 `DesktopLyricsButton`（`Icon.DesktopLyrics`，启用时强调色高亮，宽/窄档位自适应间距 `38` / `34 DIP`）；`Views/SystemTrayHost.cs` 右键菜单新增 `桌面歌词` 与 `锁定桌面歌词` 勾选菜单项（未启用桌面歌词或存在模态窗时自动禁用）。
  - **设置页卡片、实时预览与回滚（`62ec61b`）**：新增 `Views/Dialogs/DesktopLyricsSettingsSection.xaml(.cs)` 挂载至 `SettingsDialog`「常规」页（开关、锁定穿透、`20–40 px` 字号滑块、4 款配色预设下拉、`重置默认位置` 按钮），加载阶段抑制预览事件，修改时即时预览生效，取消/关闭自动按打开前快照回滚（含位置/宽度重置回滚）。
  - **双遍零侵蚀描边排版、Win32 穿透互操作与双浮窗（`5cd8206`、`7374f93`）**：
    - `Views/DesktopLyrics/OutlinedLyricTextControl.cs` 优先读取 `LyricsFont` 字体资源（回退 `LXGW WenKai, Segoe UI Variable Text, Microsoft YaHei UI`），以几何与冻结画刷/画笔缓存复用实现轻量矢量渲染（无位图投影特效）：`Pass 0` 柔和下偏阴影 → `Pass 1` 外圈深色圆角描边 → `Pass 2` 未侵蚀亮色渐变/纯色内填。
    - `Views/DesktopLyrics/DesktopLyricsWin32Interop.cs` 封装 `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`、`WM_MOUSEACTIVATE → MA_NOACTIVATE` 钩子、`WS_EX_TRANSPARENT` 鼠标穿透切换与物理像素坐标/窗口矩形读取（`GetCursorPos` / `GetWindowRect`）。
    - `Views/DesktopLyrics/DesktopLyricsWindow.xaml(.cs)` 实现透明无激活悬浮双行歌词主窗（固定槽高防跳动、`160 ms` 悬停浮现衬底框与紧凑工具栏：曲目标题、上一首/播放暂停/下一首、`A-`/`A+`、锁定、关闭，以及左右边缘拖拽调宽和窗体拖动）；`7374f93` 修复最小宽度 `420 DIP` 下工具栏裁切问题并加固鼠标捕获释放生命周期。
    - `Views/DesktopLyrics/DesktopLyricsUnlockWindow.xaml(.cs)` 实现锁定穿透态 `28×28` 纯图标解锁悬浮徽章（仅显示 `Icon.Unlock`，无文字胶囊）。
  - **浮窗宿主、`250 ms` 悬停监控与托盘持久生命周期（`6786491`）**：新增 `Views/DesktopLyrics/DesktopLyricsWindowHost.cs`，负责懒创建双浮窗（均不设置 `Owner`，避免主窗最小化/隐藏至托盘时连带隐藏桌面歌词）、曲目与歌词集合监听、显示器分辨率/DPI 变化重钳制（`SystemEvents.DisplaySettingsChanged`）、`400 ms` 拖动/缩放边界防抖落盘、`80 ms` 轮询配合 `LockedHoverProbeState` 的 `250 ms` 物理像素悬停判定（含 `>= 8 DIP` DPI 缩放桥接区防止光标从歌词区移向解锁徽章时闪烁）及退出确定性销毁；`App.xaml.cs` 显式设置 `MainWindow = mainWindow` 与 `ShutdownMode = ShutdownMode.OnMainWindowClose`，确保无属主浮窗既能在托盘常驻又不阻塞应用退出；`MainWindow.xaml.cs` 挂载 `_desktopLyricsHost` 并在关闭时对称 `Dispose()`。
  - `D-player.WinUI/` 严格维持 **0 diff**。

---

## 1. 四大入口、4 款晶透字色预设与交互契约

| 入口 / 预设 / 机制 | 行为与参数 | 作用域 |
|---|---|---|
| `Ctrl+D` | 切换桌面歌词显隐（文本输入框聚焦仍响应，长按重复与模态/菜单阻塞时忽略） | 主窗口（`WindowShortcutResolver`） |
| 底栏 `DesktopLyricsButton` | 切换桌面歌词显隐，启用态图标呈强调色，紧邻沉浸播放页入口 | `PlayerBar` |
| 系统托盘右键菜单 | `桌面歌词` 勾选切换、`锁定桌面歌词` 勾选切换（未启用或模态阻塞时禁用） | `SystemTrayHost` |
| 设置 → 常规 → 桌面歌词 | 开关、锁定穿透、`20–40 px` 字号滑块、4 款配色、重置默认位置，支持实时预览与取消回滚 | `SettingsDialog` |
| 4 款晶透配色预设 | `TwilightCrystal`（暮紫晶白，默认）/ `VividViolet`（晴紫琉璃）/ `FrostCyan`（冰青晴璃）/ `WarmAmber`（暖金琥珀） | `DesktopLyricsPaletteCatalog` |
| 锁定穿透与解锁徽章 | 主窗切 `WS_EX_TRANSPARENT` 并强隐工具栏；物理像素光标在歌词区或桥接区停留 `250 ms` 后显露 `28×28` 纯图标解锁按钮 | `DesktopLyricsWindowHost` / `DesktopLyricsUnlockWindow` |
| 沉浸播放页互斥 | `NowPlayingSession.IsOpen == true` 时挂起桌面歌词显示与悬停探测，退出沉浸页后自动恢复 | `MainViewModel.OnNowPlayingStateChanged` |
| 无属主托盘常驻生命周期 | 双浮窗均不设 `Owner` 且带 `WS_EX_TOOLWINDOW \| WS_EX_NOACTIVATE`；隐藏主窗到托盘时浮窗持续可见，主窗关闭时由宿主刷盘并销毁 | `App.xaml.cs` / `MainWindow.xaml.cs` / `DesktopLyricsWindowHost` |

---

## 2. 门禁、测试与发布核对

| 项 | 方法 / 命令 | 实测结果（2026-12-29） |
|---|---|---|
| 门禁 1（Core+WPF+Tests 构建） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full`（Gate 1） | **0 个警告 / 0 个错误**（2.91 s） |
| 门禁 2（默认测试） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **1123 通过 / 0 失败 / 0 跳过**（4 s 711 ms；dll 4 s 458 ms） |
| 真实音频回归 | `dotnet test D-player.slnf -c Debug -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（13 s 584 ms；dll 13 s 332 ms） |
| 门禁 3（WinUI 编译与零改动） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full`（Gate 3） | **0 个警告 / 0 个错误**（10.76 s）；`git diff --stat ddf5ffa..HEAD -- D-player.WinUI/` = **空（0 diff）** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | **0 警告 / 0 错误**；单文件产物 `D-player.exe` = **`30,447,996 B`**（`30.45 MB` / `29.04 MiB`，较 Phase 44 `30,351,740 B` 增 **`+96,256 B`** / `+94.0 KB`）；发布目录共 4 个文件（`appsettings.json`、`D-player.Core.pdb`、`D-player.exe`、`D-player.pdb`），**0 个 `.dll` / 0 个第三方原生 DLL** |
| 零新包 / 零新抑制 | `git diff ddf5ffa..HEAD -- . ':!docs/'` 扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0 / 0** |
| Core 零 WPF / WinRT 依赖 | 扫描 `D-player.Core/**/*.cs`（排除 `obj`/`bin`） | **0 命中** |

- 全量测试口径：**1132 = 1123 默认 + 9 真实音频**。说明：Phase 44 收官为 `1094 + 9 = 1103`；**Phase 45 净增 +29 条默认测试**（`DesktopLyricsModelsAndResolverTests` +6、`DesktopLyricsSessionControllerTests` +6、`DesktopLyricsEntrypointsContractTests` +3、`DesktopLyricsHostAndMainWindowContractTests` +5、`DesktopLyricsSettingsXamlTests` +4、`DesktopLyricsWindowsContractTests` +4、`WindowShortcutResolverTests` +1，并扩充 `WindowShortcutCatalogTests`、`JsonContractParityTests` 与 `ThemePaletteParityTests`）。
- Release 单文件发布目录（`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish`）文件清单：
  - `D-player.exe`：`30,447,996 B`（`30.45 MB` / `29.04 MiB`）
  - `D-player.Core.pdb`：`383,028 B`
  - `D-player.pdb`：`249,844 B`
  - `appsettings.json`：`338 B`

---

## 3. 耦合审计核对

脚本：`pwsh -NoProfile -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 44 基线 | Phase 45 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`** |
| `M3 layer violations` | `0 violations` | **`0 violations`** |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 IPlaylistService / ISettingsPersistence / ITrackMetadataReader / ILibraryScannerService / ILibraryCache` | `2 / 2 / 2 / 3 / 2` | **`2 / 2 / 2 / 3 / 2`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`**（Top 5：`PlaylistsViewModel.cs` `588`、`PlayQueueDrawer.xaml.cs` `588`、`PlaylistViewModel.cs` `581`、`DesktopLyricsWindowHost.cs` `578`、`ReplayGainScanWorkerPool.cs` `575`；`MainWindow.xaml.cs` `567`；Phase 45 最大新增 C# 文件为 `DesktopLyricsWindowHost.cs` `578`、`DesktopLyricsModels.cs` `377`、`DesktopLyricsWindow.xaml.cs` `335`、`OutlinedLyricTextControl.cs` `290`） |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

---

## 4. 已知边界与明确非目标

- **适用壳范围**：仅面向 Core + WPF 主壳；`D-player.WinUI` 维持冻结零改动。
- **渲染与排版取舍**：采用 WPF 矢量 `DrawingContext` 两遍描边与偏移软阴影（无 GPU `DropShadowEffect` 位图特效），仅呈现主行与副行两行固定槽高歌词（不引入逐字卡拉 OK 进度染色动画、桌面右键弹出菜单或独立歌词偏移微调面板）。
- **悬停与系统边界**：锁定穿透态依赖 Win32 `GetCursorPos` / `GetWindowRect` 以 `80 ms` 间隔在主窗可见且锁定时检测（解锁后立即停表）；不注册全局低级鼠标钩子，不跨进程注入其他全屏独占游戏画面。
- **与沉浸播放页关系**：`NowPlayingSession.IsOpen` 为真期间仅临时抑制桌面歌词可见性，不改写用户的 `DesktopLyricsEnabled` 持久化偏好。

---

## 5. 人工验收清单（Manual Acceptance Checklist）

- [ ] **四大入口与状态同步**：分别通过 `Ctrl+D`、底栏 `DesktopLyricsButton`、系统托盘右键菜单与「设置 → 常规 → 桌面歌词」开关桌面歌词，确认四处状态勾选/高亮严格同步；在设置弹窗修改字号/配色/锁定并点击「重置默认位置」，确认桌面实时预览生效，点击「取消」后完整回滚原状（含位置与宽度）。
- [ ] **双行显示与四款字色预设**：依次播放双语同步歌词、单语同步歌词、无歌词曲目与未加载曲目，确认双语优先译文、单语顺延下句预览并跳过空行、回落标题/艺术家；切换「暮紫晶白 / 晴紫琉璃 / 冰青晴璃 / 暖金琥珀」四款预设与浅/深双主题，确认 `LyricsFont` 双遍描边字形清晰锐利且零内填侵蚀。
- [ ] **悬停工具栏、`MinWidth=420` 与拖拽缩放**：在解锁态悬停桌面歌词，确认衬底框与顶部工具栏平滑浮现；将窗口宽度拖窄至 `420 DIP`，确认曲目标题省略且全部按钮无裁切；验证拖动移动、左右边缘缩放、上一首/播放暂停/下一首、`A-`/`A+` 调字号及重启后几何位置恢复。
- [ ] **锁定穿透与 `250 ms` 解锁徽章**：锁定桌面歌词后尝试点击/框选歌词下方桌面或应用，确认鼠标完全穿透且不抢夺焦点（`WS_EX_NOACTIVATE`）；将光标移至歌词区域悬停 `250 ms`，确认顶部浮现 `28×28` 纯图标解锁徽章，跨桥接区移向解锁按钮不闪烁，点击立即恢复可操作态。
- [ ] **沉浸播放页互斥与托盘常驻**：开启桌面歌词后按 `Ctrl+I` 或 `F11` 进入沉浸播放页，确认桌面歌词自动隐藏且不抢占屏幕，退出沉浸播放页后自动恢复；开启「关闭到托盘」后关闭主窗口隐藏至托盘，确认桌面歌词仍持续显示并可经托盘菜单开关/锁定，随后从托盘「退出」确认进程干净结束无残留窗口。
