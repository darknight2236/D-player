# D-player Phase 45 设计：双行可穿透桌面歌词（Desktop Lyrics）

> 日期：2026-12-28 · 状态：用户已审阅定稿 · 范围：`D-player.Core` + WPF 主壳（`D-player.WinUI/` 严格 0 diff）

## 1. 意图与动机

阶段 44 交付了前台专注听歌的沉浸式「正在播放」页与真全屏模式；但在用户日常写代码、浏览网页、处理文档等将 D-player 切到后台、最小化或收进系统托盘的“后台伴听”场景中，屏幕上仍缺少一个不打断手头工作、不遮挡鼠标点击的歌词陪伴形态。

本阶段新增**双行可穿透桌面歌词**：
1. **高辨识度纯描边双行悬浮字**：平时完全无背景底框，采用与霞鹜文楷优先字体栈一致的**双遍几何绘制**（底层圆角深色外描边与柔阴影 + 顶层零侵蚀明亮渐变字芯），在深色代码编辑器、纯白明亮网页与彩色复杂壁纸上均清晰舒展。
2. **双语与单语统一的居中「上主下副」节奏**：遇到双语同步歌词时显示「上行当前原文 + 下行当前译文」；遇到单语同步歌词时自动显示「上行当前句 + 下行下一句预读」；无同步歌词或未播放时平滑回退曲目信息与品牌名。
3. **跨进程鼠标穿透与原地纯图标解锁**：未锁定时鼠标移入淡入半透琉璃框与迷你控制条（可拖拽移动、左右拉宽、播控、调字号、锁定或关闭）；开启锁定后歌词主窗启用系统级 `WS_EX_TRANSPARENT` 100% 穿透，光标在歌词范围内悬停满 `250 ms` 时于顶部居中单独浮出一枚 `28×28` 纯矢量锁头微钮，支持原地一键解锁且全程不抢夺底层窗口焦点。

## 2. 目标 / 非目标 / 反目标

**目标**

- 采用用户确认的**视觉方案 A（全程居中「上主下副」纯描边无底衬）**：
  - 双语同步行：上行主字号高亮展示原文（`PrimaryText`），下行副字号展示译文（`SecondaryText`）；
  - 单语同步行：上行主字号高亮展示当前句，下行副字号柔和预读下一句非空歌词；
  - 前奏未到首句时间戳：上行展示曲名，下行预读第一句歌词（无词则回退艺术家）；
  - 纯文本非同步歌词或无歌词曲目：上行展示曲名，下行展示艺术家（无艺术家回退专辑）；未装载任何曲目时单行居中展示 `D-player`，始终保持双行容器高度稳定不跳动。
- 采用**路线一（双浮窗分离架构 + Core 纯函数状态机）**：
  - 主歌词窗 `DesktopLyricsWindow` 与独立 `28×28` 解锁微窗 `DesktopLyricsUnlockWindow` 均为无 `Owner` 的顶层工具浮窗（`WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`），主窗口最小化或隐藏至系统托盘时桌面歌词继续置顶常驻，点击歌词工具条或解锁小锁头**绝不抢走**底层活动窗口的键盘输入焦点；
  - 锁定态下主歌词窗直接挂 `WS_EX_TRANSPARENT` 实现内核级跨进程点击穿透，仅在「桌面歌词实际可见且处于锁定态」时启用低频物理屏幕坐标探测，悬停 `250 ms` 后浮现独立 `28×28` 纯单色描边矢量解锁图标按钮（无文字标签，仅带悬停 `ToolTip`）。
- 提供 4 套经亮白网页与深色背景双重验证的字色预设（**暮紫晶白 [默认] / 晴紫琉璃 / 冰青晴璃 / 暖金琥珀**）与 `20–40 DIP` 主字号调节（工具条 `A-` / `A+` 步进 `±2 DIP`）。
- 打通四处控制入口：`PlayerBar` 左下角「桌面歌词」开关按钮（位于沉浸播放页按钮右侧）、系统托盘右键菜单（「桌面歌词」勾选开关 +「锁定桌面歌词」勾选开关）、主窗口快捷键 `Ctrl + D`，以及设置弹窗「常规」页底部「桌面歌词」配置卡片（支持实时预览、取消回滚与「重置默认位置」）。
- **与阶段 44 沉浸播放页自动互斥退让**：当主窗口处于沉浸播放页（含窗口内手动、`AutoIdle` 及 `F11` 真全屏）期间，桌面歌词与解锁微窗自动暂时隐藏（不改动用户开启偏好）；退出沉浸播放页后自动恢复显示。
- 开关、锁定状态、主字号、字色预设及浮窗坐标/宽度全部持久化至 `%LocalAppData%\D-player\settings.json`，并在启动或拔插副屏时自动执行虚拟屏幕边界防越界夹紧。

**非目标（本阶段不做）**

- 带专辑封面、进度条与完整亚克力卡片的「琉璃迷你悬浮窗（Mini Player）」（已与用户约定留待后续阶段独立设计）。
- 逐字卡拉 OK 扫光染色（`.qrc` / `.krc` / 增强型逐字时间戳进度擦除）。
- 全局系统级 `RegisterHotKey` 热键（本阶段 `Ctrl + D` 保持与既有 `Ctrl + I` / `Ctrl + L` 一致的主窗口内快捷键口径；后台盲操可通过系统托盘菜单与桌面歌词原地悬浮条/小锁头完成）。
- 竖排桌面歌词或停靠挤压桌面工作区（`SHAppBarMessage` 任务栏嵌入）。
- `D-player.WinUI/` 任何改动。

**反目标（做到了也算失败）**

- 把 `DesktopLyricsWindow.Owner` 设为主窗口，导致主窗口最小化或关闭到系统托盘时桌面歌词被 Windows 连带隐藏消失。
- 未关闭无 `Owner` 的浮窗宿主，导致退出 D-player 时主窗口已关但后台进程残留不退出；或按 `Alt + F4` 意外销毁单例歌词窗后无法再次打开。
- 点击桌面歌词工具条切歌、调字号或点击 `28×28` 小锁头解锁时，把用户正在打字的代码编辑器、浏览器或游戏切失焦。
- 使用向字形内部侵蚀的单层居中粗黑描边，导致复杂汉字与日文汉字笔画糊成黑团、在亮白网页上难以辨认。
- 在桌面歌词关闭或未锁定时仍然空转 `GetCursorPos` 轮询计时器浪费 CPU。
- 在混合高分屏（125% / 150% / 200% 或双屏异构 DPI）下混用物理像素与 WPF DIP 做悬停命中判定，导致鼠标移到歌词上却触发不了 `28×28` 小锁头或位置偏移。

## 3. 约束

- `D-player.Core` 保持 `net11.0-windows` 100% WPF-free / WinRT-free；`Tests/D-player.Tests.csproj` 保持同目标框架且不引用 WPF。
- `D-player.WinUI/` 严格维持 **0 diff**，且通过 Gate 3 编译。
- `IPlaybackService` 维持 **25 个成员**（M4）；既有 6 个受审计公开接口成员数全部保持不变。
- 耦合审计：`M2 = 0`（零命名空间环路）、`M3 = 0`、`M5`（Core + WPF 受扫描层目录 `.cs` > 600 行）= `0`、`M6 = none`。
  - 当前高水位文件保护：`PlaylistsViewModel.cs`（588 行）、`PlayQueueDrawer.xaml.cs`（588 行）、`PlaylistViewModel.cs`（581 行）、`MainViewModel.cs`（562 行）、`MainWindow.xaml.cs`（558 行）、`SystemTrayHost.cs`（517 行）均不得突破 600 行；Core 门面扩展拆入 `MainViewModel.DesktopLyrics.cs` partial 与独立控制器，WPF 浮窗协调拆入 `DPlayer.Views.DesktopLyrics` 子命名空间（单向被 `DPlayer.Views` 引用，自身仅引用 `DPlayer.Views.Theming` 与 Core 命名空间，严禁反向 `using DPlayer.Views;`）。
- 新增色板画刷键必须在 `Themes/Palettes/DarkTwilight.xaml` 与 `LightFrost.xaml` 中 **100% 镜像对齐**（通过 `ThemePaletteParityTests`），视图/控件仅用 `{DynamicResource}` 引用色板画刷，不在 `GradientStop.Color` 上绑 `DynamicResource`，不在 XAML 写 `ClearTypeHint="Enabled"`。
- 新增快捷键 `Ctrl + D` 必须同步接入 `ShortcutKey` / `WindowShortcutAction` / `WindowShortcutResolver` / `WindowShortcutCatalog`（通过 `WindowShortcutCatalogTests` 防漂移单测）。
- 0 警告 / 0 错误，零 `#pragma warning disable` / `<NoWarn>`，零新 NuGet 包，Release 单文件发布保持 **0 个第三方原生 DLL**。

## 4. 技术方案对比（用户已选定路线一）

| 方案 | 做法简述 | 取舍与结论 |
|---|---|---|
| **路线一（已选定）：双浮窗分离架构（`WS_EX_TRANSPARENT` 主歌词窗 + 独立 `28×28` 解锁微窗）+ Core 纯函数控制器** | `D-player.Core` 提供纯同步 `DesktopLyricsSessionController`、双行快照解析器 `DesktopLyricsLineResolver` 与边界夹紧策略；WPF `DesktopLyricsWindowHost` 托管无 `Owner` 的透明主歌词窗与独立 `28×28` 解锁微窗（均挂 `WS_EX_TOOLWINDOW \| WS_EX_NOACTIVATE`）；锁定时主窗挂 `WS_EX_TRANSPARENT`，由低频物理像素 `GetCursorPos` + `GetWindowRect` 满 `250 ms` 唤出独立小锁头微窗。 | **采用**。内核级跨进程鼠标穿透零漏点、零样式切换闪烁、不抢底层焦点，Core 逻辑可 100% 纯函数单测且不撑大 `MainWindow` / `MainViewModel`。 |
| **路线二：单窗口动态摘挂 `WS_EX_TRANSPARENT` 或 `WM_NCHITTEST`** | 歌词与小锁头同处一窗；光标移入小锁头区域时临时摘除整窗 `WS_EX_TRANSPARENT`（因 `HTTRANSPARENT` 无法跨进程穿透）。 | **放弃**。摘除穿透期间整窗短暂恢复拦截点击，快速操作底层应用时易偶发吞点击及分层窗口重提交微闪。 |
| **路线三：纯 Win32 `UpdateLayeredWindow` 原生自绘窗口** | 脱离 WPF 视觉树，用 GDI+/D2D 位图手写双行歌词、工具栏按钮、命中测试与 DPI 重绘。 | **放弃**。无法复用既有矢量图标集、主题令牌与布局体系，维护成本远高于收益。 |

## 5. 核心状态机、双行解析与交互行为

### 5.1 Core 模型与预设目录（`D-player.Core/Models/DesktopLyricsModels.cs`）

1. **字色预设目录（`DesktopLyricsPaletteCatalog`）**：
   - 定义纯数据值类型 `RgbaColor(byte R, byte G, byte B, byte A = 255)` 与预设记录 `DesktopLyricsPaletteOption(string Key, string DisplayName, RgbaColor PrimaryTop, RgbaColor PrimaryMid, RgbaColor PrimaryBottom, RgbaColor SecondaryFill, RgbaColor OuterStroke, RgbaColor DropShadow)`（100% WPF-free）。
   - 固定 4 套预设（非法或空键值由 `NormalizeKey(string?)` 统一归一化为 `"TwilightCrystal"`）：
     - `"TwilightCrystal"`（**暮紫晶白**，默认）：主句垂直渐变 `#FFFFFF → #EBE3FF → #C9B5FF`，副句 `#F6F7FC`，外描边 `rgba(24, 20, 44, 0.86)`，柔阴影 `rgba(10, 10, 24, 0.44)`；
     - `"VividViolet"`（**晴紫琉璃**）：主句 `#F3EDFF → #CBB8FF → #A58AFF`，副句 `#F4F5FB`，外描边 `rgba(24, 20, 44, 0.88)`；
     - `"FrostCyan"`（**冰青晴璃**）：主句 `#FFFFFF → #CCF3FF → #82DAFF`，副句 `#F3F9FD`，外描边 `rgba(18, 30, 51, 0.86)`；
     - `"WarmAmber"`（**暖金琥珀**）：主句 `#FFFFFF → #FFEAC0 → #FFC978`，副句 `#FAF6EF`，外描边 `rgba(38, 25, 20, 0.86)`。
2. **字号与几何策略（`DesktopLyricsLayoutPolicy`）**：
   - 主字号：默认 `28`（DIP），最小 `20`，最大 `40`，工具条步进 `±2`（`ClampFontSize(int)`）。
   - 副字号：双语译文取 `Math.Max(14, (int)Math.Round(primaryFontSize * 0.72))`，单语下一句预读与无词副行取 `Math.Max(15, (int)Math.Round(primaryFontSize * 0.78))`。
   - 窗口宽度：默认 `760` DIP，最小 `420` DIP，最大 `1400` DIP（同时受当前工作区宽度减 `32` DIP 约束）。
   - 坐标计算与防越界夹紧（纯矩形数学函数，方便零 UI 单测）：
     - `ResolveInitialBounds(double? savedLeft, double? savedTop, double savedWidth, double windowHeight, DesktopRect primaryWorkArea, DesktopRect virtualScreen)`：
       - 若 `savedLeft` 或 `savedTop` 为 `null` 或非有限数：在 `primaryWorkArea` 水平居中（`Left = workArea.Left + (workArea.Width - width) / 2`），底部留白 `48` DIP（`Top = workArea.Bottom - windowHeight - 48`）；
       - 若已有保存坐标：将其夹紧至 `virtualScreen` 内（保证整个浮窗不超出当前虚拟屏幕可见边界，副屏拔出后自动拉回可见屏幕内）。

### 5.2 纯函数双行快照解析器（`DesktopLyricsLineResolver`）

输入 `(Track? currentTrack, IReadOnlyList<LyricLineItem> lyricItems, int activeLyricIndex, bool hasLyrics, bool isSyncedLyrics)`，输出不可变快照 `DesktopLyricsSnapshot(string PrimaryText, string SecondaryText, DesktopLyricsSecondaryKind SecondaryKind, string ToolbarTitle)`（其中 `SecondaryKind` 为 `None / Translation / NextLinePreview / Metadata`）：

1. **未装载曲目（`currentTrack is null`）**：
   - `PrimaryText = "D-player"`，`SecondaryText = ""`，`SecondaryKind = None`，`ToolbarTitle = "D-player"`。
2. **有同步歌词（`hasLyrics && isSyncedLyrics && lyricItems.Count > 0`）**：
   - **命中活跃行（`0 <= activeLyricIndex < lyricItems.Count`）**：
     - 设 `current = lyricItems[activeLyricIndex]`（若 `current.PrimaryText` 为空白，用 `"⋯"` 间奏占位符替代以防主行塌陷）；
     - **双语分支**（`!string.IsNullOrWhiteSpace(current.SecondaryText)`）：`PrimaryText = primary`，`SecondaryText = current.SecondaryText.Trim()`，`SecondaryKind = Translation`；
     - **单语分支**（无译文）：向后查找第一条 `i > activeLyricIndex` 且 `!string.IsNullOrWhiteSpace(lyricItems[i].PrimaryText)` 的行作为预读下一句；找到则 `SecondaryText = next.PrimaryText.Trim()`、`SecondaryKind = NextLinePreview`；若已是全曲最后一句非空词，则 `SecondaryText = ""`、`SecondaryKind = None`。
   - **前奏等待首句（`activeLyricIndex < 0`）**：
     - `PrimaryText` 取曲名（非空 `Title` → 去后缀文件名 → `"未知曲目"`）；
     - 向后查找第一条非空 `lyricItems[i].PrimaryText`：若存在则作为 `SecondaryText`（`SecondaryKind = NextLinePreview`），让前奏期间即可预读首句；否则回退艺术家名（`SecondaryKind = Metadata`）。
3. **纯文本非同步歌词或无歌词（`!hasLyrics || !isSyncedLyrics || lyricItems.Count == 0`）**：
   - `PrimaryText` 取曲名（同上回退链）；
   - `SecondaryText` 优先取非空 `Artist`，为空则取非空 `Album`，均为空则 `""`（`SecondaryKind = Metadata` 或 `None`）。
4. **悬浮工具条标题（`ToolbarTitle`）**：
   - 有 `Artist` 与 `Title` 时为 `"{Artist} - {Title}"`，仅有其一时取非空项，均无时回退文件名或 `"D-player"`。

### 5.3 会话与持久化控制器（`D-player.Core/ViewModels/DesktopLyricsSessionController.cs`）

- 维护状态：
  - `IsEnabled`（默认 `false`，持久化 `AppSettings.DesktopLyricsEnabled`）
  - `IsLocked`（默认 `false`，持久化 `AppSettings.DesktopLyricsLocked`）
  - `FontSize`（默认 `28`，范围 `20..40`，持久化 `AppSettings.DesktopLyricsFontSize`）
  - `PaletteKey`（默认 `"TwilightCrystal"`，持久化 `AppSettings.DesktopLyricsPalette`）
  - `IsSuppressedByNowPlaying`（会话态，跟随 `NowPlayingSessionController.IsOpen` 实时同步，**不**落盘）
  - **`IsEffectiveVisible => IsEnabled && !IsSuppressedByNowPlaying`**
- 行为契约：
  - `Initialize(AppSettings settings)`：启动时静默水化 `IsEnabled`、`IsLocked`、`FontSize`、`PaletteKey`（抑制回写 `settings.json`）。
  - 用户通过底栏按钮、托盘菜单、快捷键 `Ctrl + D`、桌面歌词工具条 `✕`、顶部 `28×28` 小锁头或工具条 `A- / A+` 修改状态时，立即触发 `StateChanged` 事件并异步 `UpdateAsync` 写回 `AppSettings`。
  - 设置弹窗预览与回滚：`PreviewAppearance(int fontSize, string paletteKey)` 仅刷新内存态与屏幕实时渲染、不写盘；保存时由 `SettingsDialog` 统一原子写盘并调用 `ApplySavedSettings(...)`；取消时恢复打开弹窗前的快照。
  - **沉浸页退让**：`MainViewModel` 监听 `NowPlayingSession.StateChanged`，同步调用 `DesktopLyrics.SetSuppressedByNowPlaying(NowPlayingSession.IsOpen)`。进入沉浸播放页或 `F11` 全屏时 `IsEffectiveVisible` 变为 `false`（底栏「词」按钮和托盘勾选仍忠实反映 `IsEnabled` 偏好）；退出沉浸页后自动恢复显示。

## 6. WPF 双浮窗、渲染与交互设计（`DPlayer.Views.DesktopLyrics`）

### 6.1 浮窗宿主与无 `Owner` 生命周期（`DesktopLyricsWindowHost.cs`）

为确保 `MainWindow.xaml.cs`（当前 558 行）保持精简，所有浮窗创建、Win32 句柄协调、坐标防抖落盘与清理均封装在 `Views/DesktopLyrics/DesktopLyricsWindowHost.cs` 中：

- **惰性创建**：若启动时 `DesktopLyricsEnabled == false`，**零浮窗实例化、零计时器分配**；仅当 `IsEffectiveVisible` 首次变为 `true` 时按需实例化 `DesktopLyricsWindow`（而 `DesktopLyricsUnlockWindow` 进一步惰性至首次进入锁定且悬停满 `250 ms` 时才创建）。
- **无 `Owner` + 防进程残留保证**：
  - 两扇浮窗均保持 `Owner = null`、`ShowInTaskbar = false`、`Topmost = true`、`WindowStyle = WindowStyle.None`、`AllowsTransparency = true`、`ResizeMode = ResizeMode.NoResize`、`Focusable = false`。
  - 当 `MainWindow` 最小化到任务栏，或因 `CloseToTray == true` 执行 `MainWindow.Hide()` 收进系统托盘时，桌面歌词浮窗完全不受影响，继续置顶展示。
  - 在 `App.xaml.cs` 中显式设置 `MainWindow = mainWindow; ShutdownMode = ShutdownMode.OnMainWindowClose;`，并在 `MainWindow.Window_Closing` 真退出分支（`_isClosing == true`）中调用 `_desktopLyricsHost.Dispose()` 显式强制关闭并销毁两扇浮窗。
  - 若 `DesktopLyricsWindow` 在非宿主销毁期间收到外部关闭请求（如系统窗口管理工具发送 `WM_CLOSE`），拦截 `e.Cancel = true` 并转为 `_vm.SetDesktopLyricsEnabled(false)`，保证后续仍可随时重新开启。

### 6.2 Win32 不抢焦点与穿透扩展样式（`DesktopLyricsWin32Interop.cs`）

在 `OnSourceInitialized` 中为浮窗 `HWND` 挂载 Win32 样式与 `WndProc` 钩子：
- 常驻扩展样式：在既有 `GWL_EXSTYLE` 基础上附加 `WS_EX_TOOLWINDOW (0x00000080) | WS_EX_NOACTIVATE (0x08000000)` —— 不出现在 `Alt + Tab` 视图，鼠标点击不会激活窗口。
- `WM_MOUSEACTIVATE (0x0021)` 钩子：始终返回 `MA_NOACTIVATE (3)` 并置 `handled = true`，双重保证点击工具条切歌、调字号或点击 `28×28` 小锁头时，用户底层编辑器/浏览器/全屏无边框应用的输入焦点纹丝不动。
- 穿透样式切换：`SetClickThrough(nint hwnd, bool enabled)` 按需置位或清除 `WS_EX_TRANSPARENT (0x00000020)`。主歌词窗在 `IsLocked == true` 时立即挂上 `WS_EX_TRANSPARENT`，在 `IsLocked == false` 时立即摘除；独立 `28×28` `DesktopLyricsUnlockWindow` 永不挂 `WS_EX_TRANSPARENT`。

### 6.3 双遍几何描边歌词控件（`OutlinedLyricTextControl.cs`）

为彻底杜绝单层描边向内吞噬汉字笔画，自定义轻量 `FrameworkElement` `OutlinedLyricTextControl`：
- 采用 `Themes/Fonts.xaml` 中的 `LyricsFont`（霞鹜文楷优先字体栈），使用 `FormattedText`（带控件当前 `PixelsPerDip`、单行 `Trimming = TextTrimming.CharacterEllipsis`、`MaxTextWidth` 约束与居中对齐）生成冻结 `Geometry`（仅当文本、字号、最大宽度或 DPI 变化时重建缓存 `Geometry`，静止帧 0 分配）。
- **`OnRender` 双遍绘制顺序**：
  1. **底层外描边遍**：使用圆头圆角连接 `Pen`（`LineJoin = PenLineJoin.Round`，主行 `Thickness = 2.6 DIP` → 实际仅向外扩展 `1.3 DIP`，副行 `Thickness = 2.1 DIP` → 向外扩展 `1.05 DIP`）绘制 `Geometry` 外轮廓（辅以 `1.5 DIP` 下移的轻量半透柔影遍，零 `DropShadowEffect` GPU 离屏位图开销！）；
  2. **顶层纯净字芯遍**：使用当前预设的垂直 `LinearGradientBrush`（主行）或高亮 `SolidColorBrush`（副行）完整填充同一 `Geometry` 内部，100% 覆盖描边画笔向内的一半宽度，确保笔画粗细与原始霞鹜文楷完全一致、明亮通透。
- **固定双行槽位防跳动**：主行与副行各自占据基于当前 `FontSize` 计算的固定行高槽位；当 `SecondaryText` 为空（如尾句或未播歌空态）时保留槽位布局高度或平滑垂直居中于同一总窗口高度内，防止唱到尾句时窗口高度突变引起顶部工具条或 `28×28` 小锁头位置跳动。

### 6.4 未锁定交互态与锁定 `250 ms` 小锁头机制

1. **未锁定态（`IsLocked == false`）**：
   - **平时（鼠标不在窗口内）**：背景与边框完全透明，顶部控制条 `Opacity = 0`（`IsHitTestVisible = false`），桌面上仅悬浮双行描边歌词。
   - **鼠标移入悬停**：`160 ms` 内淡入圆角半透琉璃衬底框（`CornerRadius="14"`，复用双主题动态色板画刷）与顶部居中紧凑琉璃工具条：
     - 布局严格对齐用户确认草稿：`[曲名摘要（左，最大 160 DIP 省略）] | [上一首] [播放/暂停] [下一首] | [A-] [A+] [锁头图标] [关闭 ✕]`。
     - **纯图标锁按钮**：仅展示 `Icon.Lock` 单色描边矢量图标（无文字标签），`ToolTip="锁定桌面歌词（鼠标穿透）"`。
   - **拖拽移动与左右边缘拉宽**：
     - 在非按钮区域按下鼠标左键拖动（基于物理屏幕 `GetCursorPos` 差值换算当前窗口 DPI 更新 `Left / Top`），松开鼠标后夹紧并经 `400 ms` 防抖将 `(DesktopLyricsLeft, DesktopLyricsTop, DesktopLyricsWidth)` 写入 `AppSettings`。
     - 悬停于窗口左右两侧 `8 DIP` 边缘热区时显示水平双向调整光标 `Cursors.SizeWE`，拖动时保持窗口水平中心锚定对称伸缩宽度（或单侧平滑拉宽，限制在 `420..1400 DIP` 内）。
2. **已锁定穿透态（`IsLocked == true`）**：
   - 进入锁定的瞬间，主歌词窗立即收起半透底框与工具条并挂上 `WS_EX_TRANSPARENT`，整块歌词区 100% 鼠标穿透。
   - **物理像素悬停探测（零混合 DPI 漂移）**：
     - 仅当 `IsEffectiveVisible && IsLocked` 时启动 `80 ms` 间隔 `DispatcherTimer`（一旦解锁、隐藏或进入沉浸播放页立即 `Stop()`）；
     - 每次 Tick 调用 Win32 `GetCursorPos(out POINT pt)` 与 `GetWindowRect(lyricsHwnd, out RECT lyricsRect)`（当小锁头已显示时，将判定热区向上并集扩展包含 `GetWindowRect(unlockHwnd)` 及两者之间 `8 px` 桥接缝隙，防止鼠标从歌词移向顶部小锁头途中因跨缝闪烁消失！）；
     - 光标连续处于热区内满 **`250 ms`** 后，在主歌词窗顶部水平居中位置定位并淡入 `28×28` 圆角矩形琉璃微窗 `DesktopLyricsUnlockWindow`（内含唯一一枚 `Icon.Unlock` 单色描边矢量按钮，无文字，`ToolTip="解锁桌面歌词"`）；
     - 光标移出联合热区后立即隐藏 `DesktopLyricsUnlockWindow` 并清零悬停计时；点击该 `28×28` 按钮即调用 `DesktopLyrics.SetLocked(false)` 原地恢复未锁定态。

## 7. 四处入口、主题色板与设置持久化

### 7.1 四处操作入口

1. **底栏左下角入口（`Views/Controls/PlayerBar.xaml`）**：
   - 将左下角原有的单枚 `NowPlayingButton` 放入水平 `StackPanel`，在其右侧新增 `32×32` `DesktopLyricsButton`（间距宽窗/中窗 `6 DIP`、窄窗 `< 715 px` `2 DIP`；在 `586 px` 最窄客户区下左侧双按钮总宽仅 `66 DIP` < `154 DIP` 可用净空，距居中播控坞仍有 `88 DIP` 安全余量，零重叠）。
   - 图标采用新增 `Icon.DesktopLyrics`，`ToolTip="桌面歌词 (Ctrl+D)"`；当 `IsDesktopLyricsEnabled == true` 时图标描边高亮为 `{DynamicResource AccentPrimary}`。
2. **系统托盘右键菜单（`Views/SystemTrayHost.cs`）**：
   - 在「静音」分隔线下方、「显示主窗口」上方新增桌面歌词分组：
     - `桌面歌词`（可勾选 `IsChecked = IsDesktopLyricsEnabled`，点击切换开启/关闭，模态弹窗阻塞时禁用）；
     - `锁定桌面歌词`（可勾选 `IsChecked = IsDesktopLyricsLocked`，仅在 `!hasModal && IsDesktopLyricsEnabled` 时可点，点击切换锁定/解锁）。
3. **主窗口快捷键（`D-player.Core/Models/WindowShortcutAction.cs`）**：
   - `ShortcutKey` 新增 `D`；`WindowShortcutAction` 新增 `ToggleDesktopLyrics`；
   - `WindowShortcutResolver.Resolve` 新增 `(ShortcutKey.D, ShortcutModifiers.Control)` → 非连发且无模态/菜单阻塞时返回 `WindowShortcutAction.ToggleDesktopLyrics`；
   - `WindowShortcutCatalog.Groups` 在「导航与列表」分组新增 `("Ctrl + D", "开启 / 关闭桌面歌词", [WindowShortcutAction.ToggleDesktopLyrics])`。
4. **设置弹窗卡片（`Views/Dialogs/DesktopLyricsSettingsSection.xaml(.cs)`）**：
   - 挂载于 `SettingsDialog.xaml` 的「常规（`PageGeneral`）」页底部（「沉浸播放页」卡片下方）：
     - `FluentToggleCheckBoxStyle` 开关：`显示桌面歌词`；
     - `FluentToggleCheckBoxStyle` 开关：`锁定桌面歌词（开启鼠标穿透）`；
     - `DockPanel` 字号滑块行：`歌词字号` + `20–40` 整数步进 `2` `Slider` + 右侧等宽数值标签（如 `28 px`）；
     - `DockPanel` 字色下拉行：`歌词配色` + 绑定 `DesktopLyricsPaletteCatalog.All` 的 `ComboBox`（暮紫晶白 / 晴紫琉璃 / 冰青晴璃 / 暖金琥珀）；
     - 右下辅助操作：`GlassSecondaryButtonStyle` 按钮 `重置默认位置`（点击将坐标草稿标记为重置回主屏底部居中默认位，若当前已打开桌面歌词则立即预览归位；取消设置时同样可回滚）。

### 7.2 持久化字段与主题资源扩展

- **`AppSettings`（`%LocalAppData%\D-player\settings.json`）向后兼容增量字段**：
  - `public bool DesktopLyricsEnabled { get; init; } = false;`
  - `public bool DesktopLyricsLocked { get; init; } = false;`
  - `public int DesktopLyricsFontSize { get; init; } = 28;`
  - `public string DesktopLyricsPalette { get; init; } = DesktopLyricsPaletteCatalog.DefaultKey;`
  - `public double? DesktopLyricsLeft { get; init; }`
  - `public double? DesktopLyricsTop { get; init; }`
  - `public double DesktopLyricsWidth { get; init; } = 760;`
  - 旧版 `settings.json` 缺省读取时自动落入“关闭、未锁定、28 号字、暮紫晶白、主屏底部居中 760 宽”，完全向后兼容，并同步受 `DPlayerJsonContext` 源生成与 `JsonContractParityTests` 保护。
- **双色板镜像键（`DarkTwilight.xaml` & `LightFrost.xaml`）与矢量图标（`Icons.xaml`）**：
  - 两套色板同步新增桌面歌词悬浮外框与工具条/小锁头专用画刷键：`DesktopLyricsHoverSurfaceBrush`、`DesktopLyricsHoverBorderBrush`、`DesktopLyricsToolbarBackground`、`DesktopLyricsToolbarBorderBrush`、`DesktopLyricsUnlockHoverBrush`（深浅主题下均保持高对比琉璃质感）。
  - `Themes/Icons.xaml` 新增 `Icon.DesktopLyrics`、`Icon.Lock`、`Icon.Unlock` 三条 24×24 Feather/Lucide 描边几何路径。

## 8. 留给实现者的自由度

- `Icon.DesktopLyrics`、`Icon.Lock`、`Icon.Unlock` 的具体 24×24 描边几何坐标，以及 `DarkTwilight` / `LightFrost` 中 5 个桌面歌词悬浮框画刷的精确不透明度微调。
- `OutlinedLyricTextControl` 内部 `FormattedText` / `Geometry` 缓存失效细节与超长单行歌词的字距/省略号裁剪微调（保证零 `DropShadowEffect` 离屏渲染开销且静止时 0 GC 分配）。
- 未锁定态下左右边缘水平拉宽是采用“双侧围绕中心对称伸缩”还是“拖拽侧单边伸缩”（以拖拽手感自然跟手、不跳动为准，宽度统一夹紧在 `420..1400 DIP`）。
- 单元测试与 XAML 契约测试的具体文件组织（需完整覆盖 `DesktopLyricsLineResolver` 全分支、`DesktopLyricsLayoutPolicy` 夹紧与默认定位、`DesktopLyricsPaletteCatalog` 归一化、`DesktopLyricsSessionController` 含沉浸页退让与预览回滚、`AppSettings` JSON 源生成契约、`WindowShortcutCatalogTests`、`ThemePaletteParityTests` 以及底栏/设置页/浮窗 XAML 契约）。
