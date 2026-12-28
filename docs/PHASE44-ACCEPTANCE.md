# Phase 44 验收记录（沉浸播放页 Now Playing、真全屏与前台闲置自动进入 · Core + WPF，2026-12-28）

- **日期**：2026-12-28
- **分支**：`master`（自隔离 worktree `feat/phase44-now-playing` 合入，基线 `d81dfd4`）
- **范围（Tasks 1–5 + 三项体验/窗口修复 + 终审修复波，共计 42 文件变更）**：
  - **会话状态机、快捷键、配置与双主题令牌（Task 1 / `7f5b34b`）**：`D-player.Core/Models/NowPlayingModels.cs` 新增 `NowPlayingOpenMode`（`Closed` / `Manual` / `AutoIdle`）、`NowPlayingIdleOption` 与 `NowPlayingIdleCatalog`（默认 `180` 秒，固定档位 `30 / 60 / 180 / 300 / 600` 秒，抖动阈值 `2.0 DIP`、自动进入唤醒位移阈值 `12.0 DIP`）；`AppSettings` 新增 `NowPlayingAutoOpenEnabled`（默认 `false`）与 `NowPlayingAutoOpenIdleSeconds`（默认 `180`）；`WindowShortcutAction` / `WindowShortcutResolver` / `WindowShortcutCatalog` 扩展 `Ctrl+I`（切换沉浸播放页）、`F11`（沉浸播放页真全屏切换）与 `Esc`（优先关闭队列抽屉，其次退出沉浸播放页）；新增纯同步状态机 `NowPlayingSessionController`（由宿主 `TimeProvider` 驱动，零后台计时器），并在 `MainViewModel` 接入 `NowPlayingSession`、`IsNowPlayingOpen` / `NowPlayingOpenMode` / `IsNowPlayingFullscreen` 与 `OpenNowPlayingManual` / `ToggleNowPlaying` / `ToggleNowPlayingFullscreen` / `CloseNowPlaying` / `ApplyNowPlayingAutoOpenSettings`；`Themes/Icons.xaml` 新增 `Icon.NowPlaying`、`Icon.Fullscreen`、`Icon.ExitFullscreen`（全集为 `37` 个 `Icon.*` Geometry + `1` 个 `IconPath` 样式，共 `38` 项资源键），`DarkTwilight.xaml` / `LightFrost.xaml` 对称新增 `NowPlayingBackdropScrimBrush` 与 `NowPlayingDockBackground`。
  - **柔化封面背景、自适应频谱、真全屏控制器与闲置监控（Task 2 / `14035b4`、`0d53667`）**：`D-player.Core/Models/CoverBoxBlurCalculator.cs` 提供纯托管 BGRA32 可分离盒式模糊（边缘钳位、强制不透明 Alpha）；`Views/Theming/SoftenedCoverBackdropCache.cs` 以 `48px` 缩略解码 + `radius=4, passes=2` 两遍盒式模糊 + 五段采样 FNV-1a 快速哈希与 `16` 项 LRU 缓存生成背景（零 WPF `BlurEffect`）；`SpectrumView` 扩展 `UseAdaptiveLayout`（32 源分桶平滑插值为 48 条自适应高度柱）与 `IsRenderingSuspended`（与右栏 `BottomSpectrumView` 严格互斥，避免双份渲染开销）；新增 `WindowFullscreenRestoreState` / `WindowFullscreenPlan` 与 `WindowFullscreenController`（联动 `TitleBar.IsTrueFullscreen`、`WindowChrome` 与 `WindowStyle.None`），进入与退出真全屏时均在 `Maximized` 状态下经由 `Normal` 中间态过渡以正确覆盖或恢复任务栏且不丢失正常窗口几何；新增 `ForegroundIdleMonitor`（仅在开启自动进入且沉浸页关闭时运行 `1s` `DispatcherTimer`，区分多媒体键不唤醒自动进入）。
  - **歌词平滑居中抽离与主界面多入口（Task 3 / `25f10e7`）**：从 `TrackInfoView.xaml.cs` 抽离共享 `LyricsSmoothScrollController`（复用 Phase 37 的 `220ms` cubic ease-out 居中、DPI 像素对齐、半视口垂直留白、4s 手动翻看让位及单击歌词行跳转恢复跟随）；`PlayerBar` 左侧新增 `NowPlayingButton`（`Icon.NowPlaying`，活跃态强调色高亮）；`TrackInfoView` 展开态与折叠态封面均新增透明热区按钮（`CoverHitTarget_Click`），悬停显示展开徽标。
  - **设置页闲置自动进入选项（Task 4 / `af71888`）**：`SettingsDialog`「常规」页新增「沉浸播放页」玻璃卡片，提供 `NowPlayingAutoOpenCheckBox` 与绑定 `NowPlayingIdleCatalog.All` 的 `NowPlayingIdleTimeoutComboBox`（未启用时置灰），保存时经 `UpdateAsync` 原子落盘并即时调用 `MainViewModel.ApplyNowPlayingAutoOpenSettings`。
  - **沉浸播放页覆盖视图、主窗口接线与紧凑布局修复（Task 5 / `d601ba9`、`01ef67e`）**：新增 `NowPlayingOverlayView`（`.xaml` / `.xaml.cs` / `.Transport.cs`），实现四层背景（主题托底 + 柔化封面 + 主题幕布 + 封面主色径向光晕）、底部 48 柱氛围频谱（`Height=78`、`Opacity=0.42`）、三态舞台（双栏剧场 / 居中封面聚焦 / 无曲目空态）、`180ms` 淡入微缩放转场、`Manual` 模式下 `3s` 控栏自动隐显与 `AutoIdle` 默认无控栏沉浸、悬浮玻璃播控栏 `GlassDock`（含 `handledEventsToo: true` 单击/拖拽 Seek 与滚轮 `±5%` 调音）；`MainWindow` 挂载 `NowPlayingOverlay`（`RowSpan=2`、`Panel.ZIndex=40`）并将 `PlayQueueDrawerOverlay` 置于 `Panel.ZIndex=60`（沉浸态自动切换 `RowSpan=2`），完整串联真全屏、闲置监控、`CloseToTray` 自动收起沉浸页、`OutputDeviceError` 退出 `AutoIdle` 并唤出主窗；`01ef67e` 收紧紧凑模式（`< 720 DIP`）垂直预算（`bottom = 102 DIP`、副标题单行省略及封面上限约束），避免 `600×500` 最小窗口出现竖向裁切。
  - **终审修复波（在 `da093b5` 之上，处理 1 Critical + 3 Important + 6 Minor）**：① `MainWindow.xaml` 移除 `PreviewKeyDown` 属性，改为 `MainWindow.xaml.cs` 在构造 `ForegroundIdleMonitor` 之后订阅 `PreviewKeyDown += MainWindow_PreviewKeyDown`（并于 `Window_Closing` 对称退订），且在 `MainWindow_PreviewKeyDown` 顶部防御性拦截 `AutoIdle`，确保唤醒键先被 `ForegroundIdleMonitor` 吞掉而不触发快捷键；② `NowPlayingOverlayView` 仅在 `IsOpen` 为真且置 `Visibility.Visible` 之后挂载 `_lyricsScroll`，在 `AnimateClose` / `OnUnloaded` 立即 `Detach()`，同时在 `LyricsSmoothScrollController.QueueCenterLine` / `TryCenterLine` / `OnPendingLayoutUpdated` 守卫 `_owner.Visibility != Visibility.Visible`，杜绝隐藏层常驻全局 `LayoutUpdated`；③ `WindowShortcutResolver` 对 `Ctrl+F` 增加 `!context.IsNowPlayingOpen` 条件，防止沉浸态把焦点偷回隐藏搜索框；④ `MainWindow.GetIdleHostState()` 与 `MainWindow_PreviewKeyDown` 共享 `IsAnyMenuOpen()`，把打开的右键菜单（`MenuBase`）纳入闲置阻塞判定；⑤ 紧凑模式 `StageContentGrid` 顶边距由 `42 DIP` 提至 `50 DIP`（避让底边 `48 DIP` 的 `TopChromeBar`），`600×500` 下 `stageH = 312 DIP`，`Dual` / `Focus` 最坏竖向总高均为 `288 DIP < 312 DIP`（留白 `+24 DIP`）；⑥ `SoftenedCoverBackdropCache` 以 `maxOffset - maxOffset / 4` 避免 `int` 溢出；⑦ `WindowFullscreenController.EnterFullscreen()` 延后至末尾置 `IsFullscreen = true`，防止中途异常卡死；⑧ `ForegroundIdleMonitor.SyncTimer()` 增加窗口可见/活跃/非最小化守卫，失焦或最小化至托盘时完全停表；⑨ 收紧 `NowPlayingSessionControllerTests` 宿主机条件复位与 `StateChanged` 精确计数断言；⑩ 修正文档资源键口径与代码护栏扫描范围。`D-player.WinUI/` 严格维持 **0 diff**。

---

## 1. 核心快捷键、配置与交互契约

| 快捷键 / 入口 | 行为与优先级 | 作用域 |
|---|---|---|
| `Ctrl+I` | 切换沉浸播放页（关闭 → `Manual` 打开；`Manual`/`AutoIdle` → 关闭） | 主窗口（无模态/菜单阻塞、非重复触发） |
| `F11` | 沉浸播放页真全屏切换（关闭 → 直接以 `Manual` + 真全屏打开，再次按 `F11` 对称直接关闭回到主界面；窗内 `Manual` 打开后按 `F11` → 翻转真全屏并退回窗内沉浸页；`AutoIdle` → 关闭） | 主窗口 |
| `Esc` | 优先级：`IsPlayQueueOpen`（先关队列抽屉）→ `IsNowPlayingOpen`（退出沉浸播放页）→ 音乐库清空搜索 | 主窗口 |
| 底栏左下角 `NowPlayingButton` / 右栏展开·折叠封面热区 | 切换或打开沉浸播放页，活跃态按钮呈强调色 | `PlayerBar` / `TrackInfoView` |
| 设置 → 常规 → 沉浸播放页 | `NowPlayingAutoOpenEnabled`（默认 `false`）+ `NowPlayingAutoOpenIdleSeconds`（默认 `180`，档位 `30 / 60 / 180 / 300 / 600` 秒，非法值归一化为 `180`） | `settings.json` + 运行时立即生效 |

---

## 2. 门禁、测试与发布核对

| 项 | 方法 / 命令 | 实测结果（2026-12-28） |
|---|---|---|
| 门禁 1（Core+WPF+Tests 构建） | `pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full`（Gate 1） | **0 警告 / 0 错误**（2.16 s） |
| 门禁 2（默认测试） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **1094 通过 / 0 失败 / 0 跳过** |
| 真实音频回归 | `dotnet test D-player.slnf -c Debug -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（8 s 841 ms；dll 8 s 608 ms） |
| 门禁 3（WinUI 编译与零改动） | `pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full`（Gate 3） | **0 警告 / 0 错误**（10.17 s）；`git diff d81dfd4 -- D-player.WinUI/` = **0 行** |
| Release 框架依赖发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --nologo -v q`（`da093b5` 实测） | **0 警告 / 0 错误**；28 个文件：引导 `D-player.exe`（`89,600 B`）+ 22 个纯托管 `.dll` + 5 个配置/调试文件，**0 个第三方原生 DLL** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true --nologo -v q`（`/flp` 校验） | **0 警告 / 0 错误**；单文件产物 `D-player.exe` = **`30,351,740 B`**（30.35 MB，较 Phase 43 `30,269,308 B` 仅增 **`+82,432 B`** / `+80.5 KB`），发布目录仅含 `D-player.exe`、`appsettings.json`、`D-player.Core.pdb`、`D-player.pdb`（**0 个 `.dll` / 0 个第三方原生 DLL**） |
| 零新包 / 零新抑制 | `git diff d81dfd4 -- . ':!docs/'`（排除 `docs/`，仅扫代码与工程文件）扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0 / 0** |
| Core 零 WPF 依赖 | 扫描 `D-player.Core/**/*.cs`（排除 `obj`/`bin`） | **0 命中** |

- 全量测试口径：**1103 = 1094 默认 + 9 真实音频**。说明：Phase 43 收官（`bc57c72`）为 `1013 + 9 = 1022`；其后至基线 `d81dfd4` 的智能歌单三态排序、多碟排序修正与侧栏多选批量操作合计 `+15` 条默认测试（基线 `1028 + 9 = 1037`）；**Phase 44 本身净增 +66 条默认测试**（`CoverBoxBlurCalculatorTests` +15、`NowPlayingIdleCatalogTests` +12、`WindowShortcutResolverTests` +2、`NowPlayingSessionControllerTests` +17、`NowPlayingEntrypointsXamlTests` +2、`NowPlayingOverlayAndMainWindowContractTests` +9、`NowPlayingSettingsXamlTests` +3、`WindowFullscreenPlanTests` +6，并扩充 `WindowShortcutCatalogTests`、`JsonContractParityTests` 与 `ThemePaletteParityTests`）。实机联调追加修复了真全屏 `WindowChrome` `GlassFrameThickness = 0` 触发 `WorkArea` `HRGN` 底部任务栏高度裁切、Win11 全屏四角圆角漏边，以及常规主界面直接按 `F11` 进全屏后再按 `F11` 对称直接退回常规主界面的行为。

---

## 3. 耦合审计核对

脚本：`pwsh -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 43 基线 | Phase 44 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`** |
| `M3 layer violations` | `0 violations` | **`0 violations`** |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 IPlaylistService / ISettingsPersistence / ITrackMetadataReader / ILibraryScannerService / ILibraryCache` | `2 / 2 / 2 / 3 / 2` | **`2 / 2 / 2 / 3 / 2`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`**（Top 5：`PlaylistsViewModel.cs` `588`、`PlayQueueDrawer.xaml.cs` `588`、`PlaylistViewModel.cs` `581`、`ReplayGainScanWorkerPool.cs` `575`、`GaplessSampleProvider.cs` `565`；`MainWindow.xaml.cs` `558`；Phase 44 最大新增 C# 文件为 `LyricsSmoothScrollController.cs` `439`、`NowPlayingOverlayView.xaml.cs` `348`、`NowPlayingSessionController.cs` `241`） |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

---

## 4. 已知边界与明确非目标

- **沉浸页覆盖范围**：仅面向 Core + WPF 主壳；`D-player.WinUI` 维持冻结零改动。
- **背景模糊实现**：采用纯托管 `48px` 缩略图两遍 BGRA32 盒式模糊与 `16` 项 LRU 缓存（非 WPF GPU `BlurEffect` Shader），在保证低 GPU/CPU 占用与零黑边前提下呈现柔化氛围背景。
- **闲置自动进入前提**：仅当主窗口处于前台活跃且未最小化、正在播放且有当前曲目、队列抽屉关闭且无打开的模态子窗或底栏临时弹窗时计时；多媒体/音量硬件键不打断也不唤醒自动进入模式。
- **明确非目标**：不包含独立副窗口分离、专辑旋转黑胶动效、屏保级全局系统闲置钩子或跨显示器独立全屏选择器；`NowPlayingOpenMode` 与全屏状态不跨进程持久化。

---

## 5. 人工验收清单（Manual Acceptance Checklist）

- [ ] **入口与双主题视觉**：分别通过 `Ctrl+I`、底栏左下角 `NowPlayingButton` 以及右栏展开/折叠态封面点击打开沉浸播放页；在「暮紫琉璃（深色）」与「霜紫晴璃（浅色）」主题下验证背景幕布、柔和封面光晕、`GlassDock` 磨砂玻璃栏与底部 48 柱氛围频谱配色协调，且热切主题立即刷新背景。
- [ ] **三态舞台与歌词交互**：依次验证有歌词曲目（双栏剧场）、无歌词曲目（居中封面聚焦）与未加载曲目（空态占位）三种舞台；确认歌词平滑居中跟随、手动滚动 4s 让位、单击同步歌词行跳转恢复跟随全部正常，且与右栏 `TrackInfoView` 无双份频谱渲染冲突。
- [ ] **真全屏往返与任务栏**：分别从「正常窗口」与「最大化窗口」按 `F11` 或点击顶部全屏按钮进入真全屏，确认画面完整覆盖任务栏且无边框留白；再次按 `F11` 或点击还原退出后，窗口严格恢复进入前的最大化态或正常几何尺寸。
- [ ] **队列抽屉与 `Esc` 优先级**：在沉浸播放页中按 `Ctrl+L` 打开队列抽屉，确认抽屉跨越全高覆盖在沉浸页之上（`ZIndex=60`）；按一次 `Esc` 仅关闭队列抽屉并保持沉浸页打开，再按一次 `Esc` 退出沉浸播放页。
- [ ] **控栏自动隐显与播放控制**：在手动打开的沉浸播放页静止鼠标 3s，确认顶栏与 `GlassDock` 平滑隐藏且光标隐藏，轻移鼠标立即唤出；悬停控栏或拖拽 `DockSeekBar` 时不自动隐藏；验证 `GlassDock` 单击/拖拽进度条跳转与音量滑块滚轮 `±5%` 微调。
- [ ] **前台闲置自动进入与唤醒**：在「设置 → 常规 → 沉浸播放页」开启开关并选 `30 秒`，保持主窗口前台播放等待 30s，确认自动进入无控栏 `AutoIdle` 模式；确认多媒体键播放/切歌不会误退出，移动鼠标（`>= 12 DIP`）或按普通键/点击鼠标立即返回主界面；验证窗口失焦、最小化、打开模态弹窗或队列抽屉期间不会触发自动进入。
- [ ] **`600×500` 最小窗口布局**：将主窗口拖至最小尺寸 `600×500`，分别打开有歌词与无歌词的长标题/长艺术家曲目沉浸播放页，确认封面、两行标题、单行省略副标题、采样率/ReplayGain 徽标与 `GlassDock` 之间无竖向裁切或重叠。
