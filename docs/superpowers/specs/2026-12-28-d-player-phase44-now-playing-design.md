# D-player Phase 44 设计：沉浸式「正在播放」页与前台空闲自动展开

> 日期：2026-12-28 · 状态：用户已审阅定稿 · 范围：`D-player.Core` + WPF 主壳（`D-player.WinUI/` 严格 0 diff）

## 1. 意图与动机

阶段 41 完成了 Aero × Fluent 双主题琉璃视觉体系，阶段 37 交付了本地双语同步歌词，但右侧 `TrackInfoView` 宽度有限（默认 220 DIP），日文/中文双语长句在窄栏内折行较多，缺少一个专门用来“放着听、看大歌词”的沉浸舞台。

本阶段新增**沉浸式「正在播放」页**：
1. **手动打开**：用户可通过底栏入口、点击右侧栏专辑封面或快捷键随时进入，默认铺满 D-player 窗口内部（保留标题栏、不突兀改变窗口尺寸），并可在页内一键或按 `F11` 切换至盖住任务栏的**真全屏**；停留至用户主动按 `Esc` 或点击收起按钮退出。
2. **前台空闲自动打开**：可在设置中开启（默认关闭）并选择等待时长；当 **D-player 窗口保持在前台且正在播放、无打开弹窗**达到设定时长没有操作时，自动在**窗口内**展开沉浸页，扮演轻量的“前台播放屏保”；随后一旦发生有效鼠标移动、点击或按键，立即自动退回原界面。

## 2. 目标 / 非目标 / 反目标

**目标**

- 采用用户选定的**方案 A（双栏剧场）**视觉布局：有歌词时左栏展示大号圆角专辑封面、曲名/艺术家/专辑与采样率/响度均衡圆角矩形微胶囊，右栏展示左对齐大字号双语同步歌词（沿用霞鹜文楷优先字体栈）；无歌词或未装载曲目时自动平滑切换为居中单栏聚焦视图；底部铺设自适应柔和氛围频谱与浮动琉璃播放控制坞。
- 严格兼容 `DarkTwilight`（深色 · 暮紫琉璃）与 `LightFrost`（浅色 · 霜紫晴璃）双主题运行时热切换。
- 支持三种手动打开入口（`PlayerBar` 左下角按钮、点击 `TrackInfoView` 展开态大封面或折叠态小封面缩略图、快捷键 `Ctrl + I` / `F11`）与手动真全屏切换（页内全屏按钮或 `F11`，退出时无损恢复进入前的普通窗口坐标或最大化状态）。
- 支持前台播放空闲自动打开（设置开关默认关闭 + 固定 5 档等待时长：`30 秒 / 1 分钟 / 3 分钟 [默认] / 5 分钟 / 10 分钟`），自动打开固定采用**窗口内模式**，并在任意有效键鼠输入时自动退出（唤醒首击/首键仅用于退出沉浸页，不误触底层暂停或按钮）。
- 抽离并复用 `TrackInfoView` 的歌词平滑居中滚动控制器（`220 ms` 三次缓出居中、`4 s` 手动翻看让位、单击同步歌词行跳转），消除双处代码漂移。
- 封面氛围背景采用 **48 px 一次性降采样 + CPU 轻量盒式柔化 + 双线性放大 + 主题玻璃幕罩**，零实时 WPF `BlurEffect` 像素着色器帧开销，隐藏态 0% 空闲渲染开销。

**非目标（本阶段不做）**

- D-player 不在前台（最小化、隐藏至托盘或切到其他软件）时的全局系统级屏保唤起，也不注册全局 Win32 键盘/鼠标钩子或拦截 Windows 系统屏保/熄屏。
- 独立悬浮桌面歌词条或迷你小窗播放器模式。
- 逐字卡拉 OK 歌词（`.qrc` / `.krc` / 增强型逐字 LRC）或在线歌词/封面联网下载。
- 沉浸页内编辑歌单、右键菜单管理曲库或调整均衡器（仅支持播放控制與呼出既有 `PlayQueueDrawer` 正在播放队列抽屉）。
- `D-player.WinUI/` 任何改动。

**反目标（做到了也算失败）**

- 自动进入或退出沉浸页时改变窗口大小、闪烁任务栏或打断音频流。
- 在真全屏状态下关闭程序（`Alt + F4` 等），把显示器全屏尺寸误写入 `settings.json` 覆盖用户原本的普通窗口坐标。
- 使用大半径 WPF `BlurEffect` 或同时跑两份可见 `SpectrumView` `CompositionTarget.Rendering` 回调，导致核显/低配机器在高分辨率下掉帧。
- 为给底栏加入口按钮而挤占 `PlayerBar` 右侧工具栏，破坏 `MinWidth = 600` 窄窗下的既有安全间距。
- 自动打开态下用户按 `Space` 或点鼠标唤醒界面时，连带把正在播放的音乐暂停或误点到底层列表按钮。

## 3. 约束

- `D-player.Core` 保持 `net11.0-windows` 100% WPF-free / WinRT-free；`Tests/D-player.Tests.csproj` 保持同目标框架且不引用 WPF。
- `D-player.WinUI/` 严格维持 **0 diff**，且通过 Gate 3 编译。
- `IPlaybackService` 维持 **25 个成员**（M4）；既有 6 个受审计公开接口成员数全部保持不变。
- 耦合审计：`M2 = 0`、`M3 = 0`、`M5`（Core + WPF 受扫描层目录 `.cs` > 600 行）= `0`、`M6 = none`。当前高水位文件（`PlayQueueDrawer.xaml.cs` 588 行、`PlaylistsViewModel.cs` 588 行、`PlaylistViewModel.cs` 581 行、`MainViewModel.cs` 529 行、`MainWindow.xaml.cs` 493 行、`TrackInfoView.xaml.cs` 471 行）不得突破 600 行，新功能必须拆入职责单一的新类/控件。
- 新增色板画刷键必须在 `Themes/Palettes/DarkTwilight.xaml` 与 `LightFrost.xaml` 中 **100% 镜像对齐**（通过 `ThemePaletteParityTests`），且所有渐变画刷完整定义在色板字典内。
- 新增快捷键必须同步接入 `ShortcutKey` / `WindowShortcutAction` / `WindowShortcutResolver` / `WindowShortcutCatalog`（通过既有防漂移单测）。
- 0 警告 / 0 错误，零 `#pragma warning disable` / `<NoWarn>`，零新 NuGet 包，Release 单文件发布保持 **0 个第三方原生 DLL**。

## 4. 技术方案对比（用户已选定路线一）

| 方案 | 做法简述 | 取舍与结论 |
|---|---|---|
| **路线一（已选定）：主窗口单宿主顶层叠层 + 降采样软化背景 + 共享歌词滚动内核** | 在 `MainWindow.xaml` 同一顶层 Grid 内挂载 `NowPlayingOverlayView`（覆盖主内容区与底栏；窗内模式保留 `Row 0` 标题栏，真全屏折叠 `Row 0` 并由 `WindowFullscreenController` 托管窗口样式与几何快照），`PlayQueueDrawerOverlay` 置于其上层可直接复用；抽离共享歌词滚动控制器，背景采用 48 px 预柔化缓存位图。 | **采用**。单 `HWND` 零焦点/亚克力撕裂、零主内容区虚拟化列表重排、低配满帧，且天然复用队列抽屉与模态弹窗层级。 |
| **路线二：独立无边框子窗口（`NowPlayingWindow`）** | 弹出第二个 `Window` 贴合主窗客户区或最大化全屏。 | **放弃**。窗内模式下双窗口跟随移动/缩放在 Win11 DWM 亚克力下易产生残影与焦点抢夺，且队列抽屉、快捷键与模态弹窗 Owner 需跨窗口同步。 |
| **路线三：主内容区页面替换 + 实时 `BlurEffect`** | 隐藏侧栏/右栏/底栏并替换中间面板，原尺寸封面直接挂大半径 `BlurEffect`。 | **放弃**。进出触发整棵主界面布局重算，且 2K/4K 下每帧频谱动画重跑大面积高斯模糊像素着色器易掉帧。 |

## 5. 核心状态机与交互行为

### 5.1 会话状态模型（`D-player.Core`）

沉浸页的打开状态属于**会话态**（不持久化到 `queue.json` 或 `settings.json`，应用重启始终回到常规主界面），由 Core 层无 UI 依赖的 `NowPlayingSessionController` 统一维护，并通过 `MainViewModel` 暴露轻量门面属性与命令：

- **`NowPlayingOpenMode` 枚举**：`Closed` / `Manual` / `AutoIdle`。
- **门面状态**：
  - `IsNowPlayingOpen`（`OpenMode != Closed`）
  - `NowPlayingOpenMode`
  - `IsNowPlayingFullscreen`（仅当 `IsNowPlayingOpen == true` 时可为 `true`；关闭沉浸页时必定自动复位为 `false`）
- **状态迁移规则**：
  1. **手动打开窗内沉浸页**（`Ctrl + I`、点击底栏按钮、点击右栏封面）：
     - 若当前 `Closed` → 进入 `(OpenMode = Manual, IsFullscreen = false)`。
     - 若当前已打开（`Ctrl + I` 或再次点击底栏按钮）：关闭至 `(Closed, IsFullscreen = false)`。
  2. **真全屏切换**（页内「全屏 / 退出全屏」按钮或 `F11`）：
     - 若当前 `Closed` 且按下 `F11` → **一步直达** `(OpenMode = Manual, IsFullscreen = true)`（用户已确认）。
     - 若当前 `OpenMode == Manual` → 翻转 `IsFullscreen`（在窗内沉浸页与真全屏沉浸页之间切换，不退出沉浸页）。
     - 若当前 `OpenMode == AutoIdle`：按 `F11` 视为唤醒输入，直接退出 `AutoIdle` 回到原界面（见 §5.2）。
  3. **手动关闭**（页内右上角收起按钮，或 `OpenMode == Manual` 下按 `Esc`）：
     - 若 `IsPlayQueueOpen == true`（沉浸页上方正开着播放队列抽屉），按 `Esc` **优先只关闭 `PlayQueueDrawer`**，保留沉浸页；再次按 `Esc` 才退出沉浸页并同步还原真全屏。
     - 点击沉浸页右上角收起按钮时：若 `IsPlayQueueOpen == true` 一并收起队列抽屉，随后退出至 `(Closed, IsFullscreen = false)`。
  4. **外部弹窗与托盘收起联动（我的决定）**：
     - 若在 `AutoIdle` 期间弹出模态对话框或输出设备报错弹窗，立即自动退出 `AutoIdle`。
     - 若用户在窗内沉浸页点击主窗口标题栏 `×` 触发“最小化到系统托盘”（`CloseToTray == true`），隐藏窗口前先自动复位 `CloseNowPlaying()`，保证从托盘恢复时回到清晰的主界面。

### 5.2 前台空闲自动打开与唤醒规则（用户已确认）

自动打开计时逻辑由 Core 纯状态机 `NowPlayingSessionController`（注入 `TimeProvider`，便于零真实等待的确定性单测）与 WPF 窗口输入监听器 `ForegroundIdleMonitor` 协作完成：

- **同时满足以下 5 项条件才累积空闲时长（任一条件不满足立即清零计时）**：
  1. 设置项 `NowPlayingAutoOpenEnabled == true`（默认 `false`）；
  2. 当前未打开沉浸页（`OpenMode == Closed`）；
  3. `MainWindow.IsActive == true` 且 `IsVisible == true` 且 `WindowState != WindowState.Minimized`（严格限定 D-player 保持在前台）；
  4. 无任何打开的子模态窗口（`!MainWindow.HasOpenModalChild`）、未展开播放队列抽屉（`!IsPlayQueueOpen`）、无打开的底栏弹出浮层或右键菜单；
  5. 播放器正在播放（`Player.PlayState == PlayState.Playing && Player.CurrentTrack is not null`）。
- **有效操作与防抖阈值**：
  - **常规态防微抖重置**：监听 `MainWindow` 预览鼠标/键盘/滚轮/触控事件；鼠标移动仅当相对上一次记录点位移 **$\ge 2\text{ DIP}$** 时才判定为用户活动并重置空闲计时（过滤光电鼠标传感器静止时的 1 px 抖动导致永远无法触发）。
  - **到达设定时长**（`30 / 60 / 180 / 300 / 600` 秒）：进入 `(OpenMode = AutoIdle, IsFullscreen = false)`（固定采用窗口内展开，绝不改窗口尺寸），同时记录进入时刻的鼠标基准坐标 `AnchorMousePosition`，并直接以**隐藏浮动控制坞与顶部按钮**的纯净挂机态呈现。
  - **自动态唤醒退出**：处于 `OpenMode == AutoIdle` 期间：
    - 鼠标相对 `AnchorMousePosition` 移动距离 **$\ge 12\text{ DIP}$**（用户已确认防震阈值）→ 立即退出至 `Closed` 并重置空闲计时；
    - 任意鼠标按下（左/右/中/侧键）、滚轮滚动、触控按下或键盘按键 → 立即退出至 `Closed`、重置空闲计时，**并将该次唤醒按键/点击标记为 `Handled = true` 吞掉**（我的决定：采用标准屏保唤醒体验，防止用户拍空格或点鼠标唤醒界面时误把音乐暂停或点中底层控件；多媒体硬件键 `MediaPlayPause / MediaNextTrack / MediaPreviousTrack` 与 SMTC 系统传输命令不受影响，也不退出 `AutoIdle`）。
  - **播完停留语义（用户已确认）**：若在 `AutoIdle` 打开期间当前专辑或歌单自然播放结束、播放器变为 `Stopped`，沉浸页**不自动关闭**，保持停留在最后一首曲目并显示暂停/停止状态，直至用户产生活动输入再退出。

### 5.3 真全屏控制器（`Views/WindowFullscreenController.cs`）

为彻底隔离 `WindowChrome`、`TitleBar` 与窗口几何持久化的耦合，由专用 `WindowFullscreenController` 托管 `MainWindow` 的全屏进出：

- **进入真全屏前快照**：记录 `SavedWindowState`（`Normal` 或 `Maximized`）与 `MainWindow` 当前有效的普通窗口矩形 `SavedNormalBounds`，同时置位 `IsFullscreen = true`，通知 `MainWindow.UpdateLastNormalBounds()` 在全屏期间**冻结更新**（即使在真全屏下直接按 `Alt + F4` 退出应用，`ResolveBoundsToPersist()` 写回 `settings.json` 的也必定是进入全屏前的普通窗口坐标）。
- **进入真全屏动作**：
  1. 折叠主窗口 `Row 0` 的 `TitleBar`；
  2. 将 `WindowChrome` 临时设为 `CaptionHeight = 0`、`ResizeBorderThickness = new Thickness(0)`；
  3. 若当前已是 `WindowState.Maximized`，先短暂切回 `WindowState.Normal`（规避 WPF 在已最大化窗口上切换 `WindowStyle.None` 时仍卡在工作区尺寸、无法盖住任务栏的已知机制），再设置 `WindowStyle = WindowStyle.None`、`ResizeMode = ResizeMode.NoResize`、`WindowState = WindowState.Maximized`；
  4. `TitleBar.ApplyWindowState()` 检测到真全屏标志时将 `ShellSurfaceRoot.Margin` 保持为 `Thickness(0)`（不走旧版工作区留边逻辑），使画面 100% 铺满主窗口当前所在显示器的完整物理屏幕（原生支持多显示器与不同 DPI）。
- **退出真全屏动作**：
  1. 恢复 `TitleBar` 可见、`WindowStyle = WindowStyle.SingleBorderWindow`、`ResizeMode = ResizeMode.CanResize`、`WindowChrome(CaptionHeight = 36, ResizeBorderThickness = new Thickness(6))`；
  2. 若 `SavedWindowState == WindowState.Maximized`，恢复为 `WindowState.Maximized`（由 `TitleBar.ApplyWindowState()` 重新套用标准隐藏边框补偿）；否则恢复为 `WindowState.Normal` 并还原 `SavedNormalBounds`；
  3. 解除 `UpdateLastNormalBounds()` 冻结。

## 6. 视觉布局与组件设计（方案 A：双栏剧场）

### 6.1 主窗口叠层关系（`MainWindow.xaml`）

`ShellSurfaceRoot` 内部 3 行 Grid（`Row 0`: `TitleBar`，`Row 1`: 主内容区，`Row 2`: `PlayerBar`）中：

1. 常规层：`ContentGrid`（`Row 1`）+ `MainPlayerBar`（`Row 2`）。
2. **沉浸播放层**：`NowPlayingOverlayView`（`Grid.Row="1" Grid.RowSpan="2"`，`Panel.ZIndex="40"`）—— 窗内模式下精准盖住主内容区与底栏、自然保留 `Row 0` 自绘标题栏；真全屏模式下 `Row 0` 折叠，`NowPlayingOverlayView` 自动撑满整个屏幕。进出均带轻量 `180 ms` 透明度 + 微缩放（`0.985 → 1.0`）过渡动画，关闭完成后置 `Visibility.Collapsed` 与 `IsHitTestVisible = false`。
3. **正在播放队列抽屉层**：既有 `PlayQueueDrawerOverlay`（调整为 `Grid.Row="1" Grid.RowSpan="2"` 当沉浸页打开时，或固定覆盖内容与底栏之上的队列区，`Panel.ZIndex="60"` —— **我的决定**：当 `IsNowPlayingOpen == true` 时允许 `PlayQueueDrawerOverlay` 跨越 `Row 1–2` 浮在沉浸页最上方，常规态保持原有 `Grid.Row="1"` 不遮挡主底栏，这样两种形态下点「播放队列 (`Ctrl + L`)」都严丝合缝）。
4. 顶层微光：`AeroSheenOverlay`（`Grid.RowSpan="3"`，`Panel.ZIndex="90"`，不拦截输入）。

### 6.2 双栏舞台与自适应退化（`NowPlayingOverlayView`）

- **背景层（零实时 `BlurEffect`）**：
  - 新增 `Views/Theming/SoftenedCoverBackdropCache.cs`（16 项 LRU 缓存，键为 `(byteLength, quickHash, isDarkTheme)`）：将封面字节按 `DecodePixelWidth = 48` 小尺寸解码为 `Bgra32`，在内存微小缓冲区上执行两遍可分离盒式柔化（耗时 < 0.2 ms/首），生成冻结 `BitmapSource` 后交由 `Image` 控件双线性拉伸铺满。
  - 上方依次叠加：双色板新增的沉浸页遮罩画刷 `NowPlayingBackdropScrimBrush`（深色暮紫暗角渐变 / 浅色霜紫柔白幕罩，确保任何高亮或纯黑封面上正文对比度均达标）与既有 `AlbumAccentSampler.GetAmbientGlowBrush` 主色径向光晕。无封面时自动回落主题底色与默认氛围光。
- **主内容舞台**：
  - **双栏有歌词态（`CurrentTrack != null && HasLyrics`）**：
    - 宽度 `>= 720 DIP` 时采用 `5* : 7*` 左右双栏（最大内容宽 `1360 DIP` 居中，超大屏不过度拉散）：
      - **左栏（42%）**：自适应圆角大封面（随视口在 `180–340 DIP` 间等比缩放，`CornerRadiusLargeCover` + 柔和阴影 + 1 px 玻璃高光描边）→ 曲名（`DisplayFont` `20–24 pt SemiBold`，最多 2 行省略）→ `艺术家 · 专辑`（`PrimaryFont` `13.5 pt`）→ 圆角矩形微胶囊行（采样率/输出模式徽标 + 已生效 ReplayGain 徽标，空值自动隐藏）。
      - **右栏（58%）**：上下带平滑渐隐 `OpacityMask` 的大字号双语歌词视口，**左对齐**排布，采用 `LyricsFont`（霞鹜文楷优先字体栈）。同步活跃行主文 `21 pt SemiBold`（全屏宽视口放大至 `24 pt`）、非活跃行 `17.5 pt`、副行译文 `13.5–15 pt`，行距与段落留白充裕；纯文本非同步歌词同样采用左对齐大字可滚动展示。
    - 窄窗紧凑双栏（`600 <= ActualWidth < 720`）：缩减左右外边距与封面上限（`150–185 DIP`），主歌词字号微调至 `18.5 pt`，保证 `MinWidth = 600, MinHeight = 500` 下零裁切、零重叠。
  - **无歌词居中聚焦态（`CurrentTrack != null && !HasLyrics`）**：
    - 自动隐藏右栏，将圆角大封面（`200–300 DIP`）、曲名、艺术家/专辑与音质微胶囊沿画面中轴线优雅居中排布。
  - **未播放空态（`CurrentTrack == null`）**：
    - 居中显示圆角占位音符封面与温和提示“暂未播放曲目”，顶部退出/全屏按钮与底部控制坞照常可用。
- **底部沉底自适应频谱**：
  - 扩展既有 `SpectrumView`：新增可选依赖属性 `UseAdaptiveLayout`（默认 `false`，保持右栏既有 32 柱 / `118 px` 行为 100% 不变；沉浸页设为 `true` 时按控件实际宽高自适应柱高上限并柔和插值展示 48 根圆顶频谱柱，整体透明度约 `0.42`）。
  - **单实例渲染门控**：当 `IsNowPlayingOpen == true` 时，`TrackInfoView` 内的 `SpectrumView` 自动挂起 `CompositionTarget.Rendering` 订阅；关闭沉浸页后立即恢复，确保全局最多只有 1 个频谱控件在逐帧驱动。
- **顶部操作按钮与底部浮动琉璃控制坞**：
  - 右上角悬浮按钮组：「全屏 / 退出全屏 (`F11`)」与「收起 (`Esc`)」（新增 `Icon.Fullscreen` / `Icon.ExitFullscreen`，复用 `Icon.ChevronDown`）。
  - 底部居中浮动 `GlassDock`（`MaxWidth = 680`）：上排为当前时间 + 可点击/拖拽进度条 + 总时长；下排左侧为随机/循环按钮，居中为上一首 / 42 px 宝石播放暂停球 / 下一首，右侧为正在播放队列按钮（带 `UpNextBadgeText` 角标）+ 静音按钮 + 紧凑音量条（支持滚轮微调音量）。
  - **手动态控制栏自动隐身**：在 `OpenMode == Manual` 下，鼠标连续 `3 秒`未移动且未悬停在控制坞/顶部按钮上、未在拖动滑块、未打开 `PlayQueueDrawer` 时，控制坞与顶部按钮平滑淡出并在沉浸页区域隐藏鼠标指针；鼠标一动即刻在 `180 ms` 内淡入恢复。

### 6.3 共享歌词平滑滚动控制器（`Views/Controls/LyricsSmoothScrollController.cs`）

将当前 `TrackInfoView.xaml.cs` 中经过阶段 37 验证的歌词滚动状态机完整提取为独立内部类 `LyricsSmoothScrollController`：
- 封装 `ScrollViewer` / `ContentHost` / `ItemsControl` 绑定、视口半高垂直内边距计算、DPI 像素对齐、`220 ms` 三次缓出 `CompositionTarget.Rendering` 居中动画、滚轮/滚动条拖拽 `4 s` 手动翻看让位，以及点击同步行 Seek 恢复跟随。
- `TrackInfoView` 与 `NowPlayingOverlayView` 各持有一个控制器实例绑定各自的 `ScrollViewer`，行为完全一致，同时使 `TrackInfoView.xaml.cs` 从 471 行大幅精简至 ~220 行。

### 6.4 三个手动入口与快捷键表

1. **底栏入口**：在 `PlayerBar.xaml` 底部控制行**最左侧**（`HorizontalAlignment="Left"`，与右侧工具组镜像对称，在 `600 px` 最窄窗口下距居中播控坞仍有 > 120 px 充裕空间）新增 `32×32` `NowPlayingButton`（`TransportAuxButtonStyle`，提示词 `"沉浸播放页 (Ctrl+I)"`，打开态图标高亮 `AccentPrimary`）。
2. **右栏封面入口**：`TrackInfoView.xaml` 的展开态封面容器（避开右上角 `CollapseCoverButton`）与收起态左侧小封面缩略图均支持手型光标点击打开沉浸页（`ToolTip="打开沉浸播放页 (Ctrl+I)"`，悬停时浮现极淡放大图标提示）。
3. **快捷键扩展（`WindowShortcutAction.cs`）**：
   - `ShortcutKey` 新增 `I`、`F11`；`WindowShortcutAction` 新增 `ToggleNowPlaying`、`ToggleNowPlayingFullscreen`、`CloseNowPlaying`。
   - `Ctrl + I`（非连发）：触发 `ToggleNowPlaying`。
   - `F11`（无修饰键、非连发）：触发 `ToggleNowPlayingFullscreen`。
   - `Esc`（无修饰键、非连发）：若 `IsPlayQueueOpen` 则先 `ClosePlayQueue`；否则若 `IsNowPlayingOpen` 则 `CloseNowPlaying`；否则走既有搜索框清空。
   - 同步更新 `WindowShortcutCatalog.Groups`（在「导航与列表」分组展示 `Ctrl + I`、`F11` 并更新 `Esc` 描述），设置页「快捷键」标签页自动同步渲染。

## 7. 设置与持久化

- **`AppSettings`（`%LocalAppData%\D-player\settings.json`）增量字段**：
  - `public bool NowPlayingAutoOpenEnabled { get; init; } = false;`
  - `public int NowPlayingAutoOpenIdleSeconds { get; init; } = 180;`
  - 新增纯模型目录 `NowPlayingIdleCatalog`：提供固定 5 档选项 `(30, "30 秒")`、`(60, "1 分钟")`、`(180, "3 分钟")`、`(300, "5 分钟")`、`(600, "10 分钟")` 与 `NormalizeSeconds(int)`（缺省或非法值统一回退 `180`）。旧版 `settings.json` 缺省反序列化后自动为“关闭 + 3 分钟”，100% 向后兼容。
- **设置弹窗（`SettingsDialog.xaml` →「常规」页）**：
  - 在「通用」卡片下方新增「沉浸播放页」标题与 `ElevatedGlassCardBorderStyle` 玻璃卡片：
    - `FluentToggleCheckBoxStyle` 圆角矩形开关：`前台播放无操作时自动打开沉浸播放页`；
    - `DockPanel` 下拉行：`空闲等待时长` + 5 档 `ComboBox`（开关关闭时置灰 `IsEnabled = false`）；
    - `CaptionText` 说明：`仅当 D-player 位于前台且正在播放、无打开弹窗时计时；自动进入后移动鼠标或按键即可返回`。
  - 点击「保存」原子写盘后立即更新 `NowPlayingSessionController` 运行时配置，无需重启应用。

## 8. 留给实现者的自由度

- `Icon.NowPlaying` / `Icon.Fullscreen` / `Icon.ExitFullscreen` 在 `Themes/Icons.xaml` 中的具体 24×24 Feather/Lucide 描边几何路径。
- `SoftenedCoverBackdropCache` 内部两遍盒式均值滤波的半径常数（建议在 48 px 缩略图上取半径 `3–4 px`，2 遍迭代即可获得非常平滑且无方块感的柔焦散景）及 `DarkTwilight` / `LightFrost` 下 `NowPlayingBackdropScrimBrush` 的精确渐变透明度微调（以深浅两套主题下双语歌词清晰易读为准）。
- `NowPlayingOverlayView` 进出 `180 ms` 过渡动画与控制坞淡入淡出的具体 `EasingFunction` 参数，以及为控制单文件行数是否将 `NowPlayingOverlayView` 的控制坞或封面聚焦区拆分为局部子控件或 `partial` 文件（保证所有 `.cs` 文件均远低于 600 行）。
- 单元测试与 XAML 契约测试的具体文件划分（需完整覆盖 `NowPlayingSessionController` 状态机与空闲计时/唤醒逻辑、`NowPlayingIdleCatalog` 参数归一化、`WindowShortcutResolver` 与 `WindowShortcutCatalog` 防漂移、`ThemePaletteParityTests` 双色板对齐、`AppSettings` JSON 源生成/反射一致性及关键视图 XAML 契约）。
