# Phase 49 验收记录（外部文件关联启动、单实例 NamedPipe 跨进程投递与 FluentMotion 120 FPS 全应用交互动效打磨 · Core + WPF，2026-12-30）

- **日期**：2026-12-30
- **分支**：`feat/phase49-external-open-motion`（基线 `master` @ `9a4861d`，实现与合流提交 `84a3159` → `a1bf6a3`）
- **范围（Tasks 1–5 + 终审收尾波，共计 58 个代码/测试/资源文件变更，+5892 / -324 行）**：
  - **纯托管外部打开模型、后缀单一事实源、`HKCU OpenWith` 规范、分桶管道命名与动效数学规划器（`84a3159`）**：
    - `D-player.Core/Models/AudioConstants.cs`（`77 LOC`）下沉播放列表后缀常量 `PlaylistExtensions`（`.m3u`/`.m3u8`/`.pls`）、`IsPlaylistFile` 与 14 项 `AllOpenWithExtensions`（10 音频 + `.cue` + 3 播放列表）作为单一事实源；`D-player.Core/Services/PlaylistFiles/PlaylistFileFormats.cs`（`25 LOC`）委托复用 `AudioConstants`，彻底守住 `DPlayer.Configuration` 不引用 `DPlayer.Services*` 的分层铁律。
    - `D-player.Core/Configuration/DPlayerDataPaths.cs`（`59 LOC`）保持 `GetSingleInstanceIdentifiers()` 既有契约不变，新增 `GetSingleInstancePipeName()` 返回 `DPlayer.SingleInstance.Pipe.<8字节规范目录SHA-256十六进制>`，使 WPF 正式目录、WinUI 目录与并行测试临时目录物理隔离。
    - `D-player.Core/Configuration/ShellIdentitySpec.cs`（`125 LOC`）新增 `AudioProgId`（`DPlayer.Audio`）、`PlaylistProgId`（`DPlayer.Playlist`）、友好类型名与纯函数 `FormatOpenCommand`、`FormatDefaultIcon`、`GetOpenWithProgId`。
    - `D-player.Core/Models/ExternalOpenModels.cs`（`110 LOC`）新增 `ExternalLaunchWakeAction`、`ExternalOpenResolvedBatch` 与纯函数 `ExternalOpenArgumentNormalizer`（剥离空白/成对引号、`file://` 本地 URI 还原、过滤裸 `"/"` 及非磁盘路径的 `-`/`/` CLI 开关并保留显式盘符根路径、路径规范化与保序忽略大小写去重）。
    - `D-player.Core/Models/MotionModels.cs`（`127 LOC`，100% WPF-free）新增 `LibraryTransitionKind`、`MotionOffset` 与 `MotionTransitionPlanner`（音乐库 4 级页面 + 搜索页深度与方向分类、页签切换位移计算、四次方缓出 `EvaluateQuarticOut`、有符号偏移物理像素取整 `SnapSignedOffsetToDevicePixel` 与歌词全程逐帧物理像素对齐 `ComputeLyricScrollOffset`）。
  - **零反射 `NamedPipe` 单实例跨进程通道、外部路径展开去重与方案 A 突发聚合协调器（`e4fd034` + `a8239cf`）**：
    - `D-player.Core/Services/SingleInstanceIpcChannel.cs`（`496 LOC`）实现零反射二进制帧协议 `SingleInstanceWireProtocol`（`Magic = 0x44504C59` / `Version = 1` / `MaxArgCount = 512` / `MaxSingleArgBytes = 32,768` / `MaxFrameBytes = 262,144`，魔数不符、越界或截断流安全丢弃且绝不向 `DPlayerJsonContext` 新增 DTO）、`SingleInstancePipeServer`（`PipeOptions.CurrentUserOnly` 内核级用户隔离、并发双槽监听防资源管理器多进程拒绝、`EnqueueInitialArguments` 与早鸟 FIFO 缓冲队列在 `AttachConsumer` 前保序暂存、`1500ms` 单连接读超时与快速无异常 `Dispose()`）及 `SingleInstancePipeClient.TrySend`（默认 `1200ms` 超时）。
    - `D-player.Core/Services/ExternalOpenPathResolver.cs`（`260 LOC`）按磁盘真实存在性将外部参数分流为可播曲目键与播放列表文件：实体音频入队、外部 `.cue` 经 `CueSheetCache.ExpandCueFileForManualInput` 展开为 `<cuePath>|01..NN` 并自动剔除同批次被该 `.cue` 覆盖的整轨音频文件、文件夹递归自然路径排序并经 `CueDirectoryExpander.Expand` 展开、播放列表归入 `PlaylistFilePaths`，最终按 `TrackLocator.NormalizeUpperKey` 保序去重。
    - `D-player.Core/ViewModels/ExternalLaunchCoordinator.cs`（`483 LOC`）+ `D-player.Core/ViewModels/MainViewModel.ExternalOpen.cs`（`41 LOC`）+ `D-player.Core/ViewModels/MainViewModel.cs`（`574 LOC`，末尾追加可选 `ILibraryScannerService? scanner = null` 零破坏既有测试与冻结 WinUI 壳；`PlaylistsViewModel.cs` `588 LOC` 与 `DPlayerJsonContext.cs` `24 LOC` 维持 `0 diff`）：基于 `TimeProvider` 驱动 `150ms` 滑动突发聚合窗口与 `600ms` 最大封顶，空参二次启动 `0ms` 即时唤醒主窗；冷启动若 `HasPendingExternalOpenTargets == true` 则跳过旧断点加载与缺失文件弹窗直达新曲，若仅传无效开关/缺失路径则照常执行断点续播；路径解析离 UI 线程后台执行，方案 A 外部音频/CUE/文件夹统一走隐藏队列 `Playlists.PlayLibraryTracksAsync(tracks, 0, "外部打开")` 100% 零污染用户歌单，`.m3u/.m3u8/.pls` 走 `ImportPlaylistFileAsync` 新建普通歌单并自动起播首曲；落实迷你悬浮窗感知默认唤醒策略（仅起播外部音频/CUE/文件夹且 `MiniPlayer.IsOpen == true` 时触发 `KeepMiniPlayer` 原位无缝切歌，空参或导入歌单或未开迷你窗时触发 `RestoreMainWindow`）。
  - **纯叶子 `FluentMotion` `120 FPS` 清晰文字动效引擎与 4 处现有动画流畅度/清晰度根因治理（`458b5d3` + 1080p 100% 实机锐度补强）**：
    - `Views/Animation/FluentMotion.cs`（`386 LOC`）+ `Views/Animation/TactilePressBehavior.cs`（`174 LOC`）：建立纯叶子命名空间 `DPlayer.Views.Animation`（仅依赖 `DPlayer.Models`，零 `DPlayer.Views*` 反向依赖），统一设置 `Timeline.SetDesiredFrameRate(..., 120)`、遵守 `SystemParameters.ClientAreaAnimation`（附单测专用 `ForceAnimationOverride`）、提供冻结缓动/时长令牌、防重入代际令牌 `MotionToken`、全仓模板与全局 `TextBlock`/`TextBox`/`ContextMenu`/`ToolTip`/`Popup` 及动画期 `LayoutUpdated` 渲染前实时锁定 `TextOptions.TextHintingMode="Fixed"`（彻底消除 1080p 100% 缩放下 `wpfgfx` 动画软抗锯齿与停稳后 1 秒模糊冷却期）、全窗口与浮层 `UseLayoutRounding="True"`、面板与弹窗进场采用 `CompositionTarget.Rendering` + `SnapSignedOffsetToDevicePixel` 逐帧物理像素步进（零 `BitmapCache` 位图降级、零文字容器 `ScaleTransform` 变形、零 `PushOpacity` 透明离屏层 ClearType 跳变）与触感按压回弹 `EnableTactilePress` / `PressScale`（`90ms` 微缩 + `160ms` `BackEase(0.22)` 回弹）。
    - **根因 1–4 治理**：
      1. `Views/Controls/PlayQueueDrawer.Animation.cs`（`152 LOC`）从 `PlayQueueDrawer.xaml.cs`（由 `588` 压至 **`441 LOC <= 588`**）拆出开合动效，全量切入 `FluentMotion` `120 FPS` 与 `LockCrispTextSubtree`（抽屉本体恒定 `Opacity = 1.0` 保 ClearType 锐度），并将 `RefreshUpNextIndices` / `ScrollCurrentTrackIntoView` / `RefreshCurrentPlaylistRows` 从抢占首帧的 `Loaded` 延后至 `DispatcherPriority.Background`；
      2. `Views/Controls/NowPlayingOverlayView.xaml(.cs)`（`366 LOC`）+ `.Transport.cs`（`217 LOC`）：舞台进出（`180ms` 不缩放纵向轻移）与 `GlassDock` 显隐（`220ms`）切入 `120 FPS` 与 `LockCrispTextSubtree`，合并冗余布局脉冲；
      3. `Views/Controls/PlaylistView.FilterAndLocate.cs`（`513 LOC`）+ `PlaylistView.xaml`：宽窗内联过滤框告别逐帧触发布局重排的 `Width` 动画与压扁字形的 `ScaleX`，改用固定宽 `210` 右锚定几何裁剪揭示（`InlineFilterClipTransform`）+ `TranslateX (8 → 0)` + `85ms` 快速透明度收束 `150ms` 合成动画，并补齐宽窗内联与窄窗下滑条的 `125ms` 对称收起动画及防重入代际令牌守卫（快速连按 `Ctrl+F` / `Esc` 零状态错乱）；
      4. `Views/Controls/LyricsSmoothScrollController.cs`（`441 LOC`）：平滑滚动时长升级为 `280ms` 四次方阻尼，经 `MotionTransitionPlanner.ComputeLyricScrollOffset` 在运动帧与终止帧全程对齐物理设备像素，兼顾高刷丝滑与 1080p 100% 汉字 1px 横笔画全程锐利。
  - **`HKCU` 非侵入式 `OpenWith` 注册表登记、`App` 单实例管道生命周期与主内容区切页动效（`3ba8f5e`）**：
    - `Views/WindowsShellIdentity.cs`（`394 LOC`）：在 `IsRegistrationSkipped`（`DPLAYER_SKIP_SHELL_REGISTRATION`）与 `IsRegisterableExecutable`（仅 `D-player.exe`）守卫之后幂等维护 `HKCU\Software\Classes\DPlayer.Audio`、`DPlayer.Playlist`、`Applications\D-player.exe`（含 `SupportedTypes`）与 14 种后缀的 `OpenWithProgids`，严禁触碰 `UserChoice` 与 `HKLM`，仅当键值实际新建或变更时才触发一次 `SHChangeNotify(SHCNE_ASSOCCHANGED)`。
    - `App.xaml.cs`（`157 LOC`）：次级进程先调用 `AllowSetForegroundWindow(AsfwAny)` 再通过 `SingleInstancePipeClient.TrySend` 投递参数（空参且管道失败时兜底原有 `PostMessageW` 唤醒）后立即退出；主实例抢到互斥锁后第一时间启动 `SingleInstancePipeServer` 并将冷启动参数压入早鸟 FIFO 首包（仅当 `_ipcServer` 构造失败为 `null` 时按 `if (_ipcServer is null && e.Args.Length > 0)` 兜底直投 `vm.SubmitExternalLaunchArguments`，严格守住单次投递），`OnExit` 确定性释放管道。
    - `Views/MainWindow.ExternalOpen.cs`（`73 LOC`）+ `Views/MainWindow.Motion.cs`（`86 LOC`）+ `Views/MainWindow.xaml.cs`（**`553 LOC <= 575`**，保持 `MainWindow_PreviewKeyDown` → `MapKey` → `DispatchShortcut` → `OpenSettingsDialog` 连续切片）：接入管道消费者与 `RestoreFromTray()` / `KeepMiniPlayer` 唤醒路由，为歌单 ↔ 音乐库切换（`165ms` `offsetY: 8`）与歌单间切换（`140ms` `offsetY: 6`, `startOpacity: 0.35`）叠加外层 `RenderTransform` 轻量进场且不干扰虚拟化滚动与定位脉冲。
  - **音乐库方向性钻取、7 模态玻璃弹窗/浮层/分段页签、右栏封面与氛围光交叉淡入及核心播控按压回弹（`645b521`）**：
    - `Views/Controls/LibraryView.Motion.cs`（`116 LOC`）+ `LibraryView.xaml(.cs)`（`167 LOC`）+ `LibrarySearchView.xaml(.cs)`（`439 LOC`；`LibraryAlbumDetailView.xaml.cs` `478 LOC <= 490` 零改动）：依据 `MotionTransitionPlanner` 对同级切换（`Artists ↔ Albums`，纵向 `8px` `155ms`）、向下钻取（`+14px` `165ms`）与返回上级（`-14px` `165ms`）施加方向性进场，进入搜索仅动画化结果容器并保持顶部搜索框绝对静止。
    - 全部 7 个模态玻璃弹窗（`SettingsDialog`、`EqualizerDialog`、`NewPlaylistDialog`、`AddToPlaylistDialog`、`TrackPropertiesDialog`、`ConfirmDialog`、`PromptDialog`）统一挂载 `motion:FluentMotion.EnableDialogEntrance="True"`；`SettingsDialog.xaml(.cs)`（`425 LOC`）5 页签与 `TrackPropertiesDialog.Motion.cs`（`23 LOC`，主文件 **`445 LOC <= 450`**）2 页签接入 `145ms` 方向性 `±10px` 微滑入。
    - `Themes/Controls.xaml`（`ComboBox` 下拉与 `DarkContextMenuStyle` `-4px → 0`）、`Views/Controls/LibraryView.xaml`（`SortContextMenuStyle` 的 `SortMenuSurface` `-4px → 0`）及 `Views/Controls/PlayerBar.xaml`（输出菜单与窄窗竖向音量胶囊 `+4px → 0`）接入 `125ms` `Timeline.DesiredFrameRate="120"` + `FillBehavior="Stop"` 浮层显现。
    - `Views/Controls/TrackInfoView.Motion.cs`（`159 LOC`）+ `TrackInfoView.xaml(.cs)`（`177 LOC`）：新增叠层 `AmbientGlowFadeOverlay` 实现 `240ms` `120 FPS` 氛围微光交叉淡入（主题热切与 `Unloaded` 确定性归零清空，杜绝残留画刷/时钟）、`200ms` 切歌封面柔和显现（`0.35 → 1.0`）及 `155ms` 封面收折/展开方向进场（`-8px` / `+8px`）。
    - `Views/Controls/PlayerBar.xaml`、`Views/Controls/NowPlayingOverlayView.xaml`、`Views/MiniPlayer/MiniPlayerWindow.xaml` 核心播控键统一挂载 `motion:FluentMotion.EnableTactilePress="True"`（主底栏 `46×46`、沉浸页 `NowPlayingOverlayView.xaml` `42×42` `ImmersivePlayOrbStyle` 与迷你窗 `34×34` 三端中心播放宝石球均为 `PressScale="0.91"`，其余传输与功能钮 `0.93`）。
  - `D-player.WinUI/` 严格维持 **0 diff**。

---

## 1. 全场景架构与行为契约

| 能力 / 入口 | 行为与规则 | 作用域 |
|---|---|---|
| 外部文件关联启动与单实例投递（方案 A） | 冷启动传参、拖放至 `D-player.exe` 与运行中跨进程投递全部经 `DPlayer.SingleInstance.Pipe.<hash>`（`CurrentUserOnly` + 零反射二进制帧 + 早鸟 FIFO 缓冲）聚合；`150ms` 滑动突发窗口 + `600ms` 封顶将资源管理器多选短进程合批为单次有序起播；音频（10 种）、`.cue`（自动展开并去重同批次整轨大文件）、文件夹（递归自然排序展开）统一进隐藏队列 `"外部打开"` 零污染用户歌单；`.m3u/.m3u8/.pls` 导入新建普通歌单并起播首曲；冷启动带有效待播项时跳过旧断点弹窗，仅带无效开关/缺失路径时照常恢复断点 | `AudioConstants` / `ExternalOpenModels` / `SingleInstanceIpcChannel` / `ExternalOpenPathResolver` / `ExternalLaunchCoordinator` / `MainViewModel.ExternalOpen` / `App.xaml.cs` / `MainWindow.ExternalOpen` |
| 窗口唤醒策略与 `HKCU OpenWith` 注册 | 纯空参二次启动 `0ms` 即时还原主窗；外部音频/CUE/文件夹在迷你悬浮窗开启时保持迷你窗原位无缝切歌（`KeepMiniPlayer`），否则唤醒主窗（`RestoreMainWindow`）；导入 `.m3u/.m3u8/.pls` 始终唤醒主窗展示新歌单。`WindowsShellIdentity` 仅在可执行文件为 `D-player.exe` 且未设置 `DPLAYER_SKIP_SHELL_REGISTRATION` 时幂等写入 `HKCU\Software\Classes`（`DPlayer.Audio` / `DPlayer.Playlist` / `Applications\D-player.exe` + 14 种后缀 `OpenWithProgids`），绝不碰 `UserChoice`/`HKLM`，仅实际变更时发一次 `SHChangeNotify(SHCNE_ASSOCCHANGED)` | `ShellIdentitySpec` / `WindowsShellIdentity` / `ExternalLaunchCoordinator` / `MainWindow.ExternalOpen` |
| `FluentMotion` `120 FPS` 清晰文字动效与流畅度治理 | 纯叶子层 `DPlayer.Views.Animation` 统一解锁 `120 FPS`、遵循系统 `ClientAreaAnimation` 无障碍开关、全仓模板与动画期 `LayoutUpdated` 渲染前锁定 `TextHintingMode.Fixed` + 全窗口/浮层 `UseLayoutRounding="True"`、面板与弹窗进场采用 `CompositionTarget.Rendering` 逐帧物理像素步进（零 `BitmapCache` 位图降级、零文字缩放变形、零透明离屏层跳变）；消除队列抽屉首帧水化卡顿、沉浸页高刷合成、歌单过滤栏 `Width` 重排（改右锚定几何裁剪揭示并补 `125ms` 对称收起）与歌词 `280ms` 四次方逐帧物理像素对齐滚动 | `MotionModels` / `FluentMotion` / `TactilePressBehavior` / `PlayQueueDrawer.Animation` / `NowPlayingOverlayView` / `PlaylistView.FilterAndLocate` / `LyricsSmoothScrollController` |
| 全应用 5 类主干过渡动效 | 覆盖主内容区（歌单 ↔ 音乐库、切换歌单）、音乐库四级钻取与搜索结果方向性进退、7 模态玻璃弹窗轻缩放浮现与菜单/下拉/音量胶囊 `125ms` `FillBehavior="Stop"` 显现、设置 5 页签与曲目属性 2 页签方向微滑入、右栏氛围光 `240ms` 交叉淡入/封面显现/收折进场，以及底栏/沉浸坞/迷你窗核心播控弹性按压回弹 | `MainWindow.Motion` / `LibraryView.Motion` / `SettingsDialog` / `TrackPropertiesDialog.Motion` / `TrackInfoView.Motion` / `Themes/Controls.xaml` / `PlayerBar.xaml` / `MiniPlayerWindow.xaml` |

---

## 2. 门禁、测试与发布核对

| 项 | 方法 / 命令 | 实测结果（2026-12-30） |
|---|---|---|
| 门禁 1（Core+WPF+Tests 构建） | `pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`（Gate 1） | **0 个警告 / 0 个错误**（0.40 s） |
| 门禁 2（默认测试） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **1370 通过 / 0 失败 / 0 跳过**（5 s 901 ms；dll 5 s 539 ms） |
| 真实音频回归 | `dotnet test D-player.slnf -c Debug -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（12 s 857 ms；dll 12 s 529 ms） |
| 门禁 3（WinUI 编译与零改动） | `pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`（Gate 3） | **0 个警告 / 0 个错误**（13.63 s）；`git status -s -- D-player.WinUI` 与 `git diff --stat 9a4861d..HEAD -- D-player.WinUI` = **空（0 diff）** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | **0 警告 / 0 错误**；单文件产物 `D-player.exe` = **`30,754,684 B`**（`30.75 MB` / `29.33 MiB`，较 Phase 48 `30,680,956 B` 增 **`+73,728 B`** / `+72.0 KB`）；发布目录共 4 个文件（`appsettings.json`、`D-player.Core.pdb`、`D-player.exe`、`D-player.pdb`），**0 个 `.dll` / 0 个第三方原生 DLL** |
| 零新包 / 零新抑制 | `git diff 9a4861d..HEAD -- . ':!docs/'` 扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0 / 0** |
| Core 零 WPF / WinRT 依赖 | 扫描 `D-player.Core/**/*.cs` | **0 命中** |

- 全量测试口径：**1379 = 1370 默认 + 9 真实音频**。说明：Phase 48 基线为 `1307 + 9 = 1316`；**Phase 49 净增 +63 条默认测试**（逐类实测用例增量：`AudioConstantsTests` +12、`ExternalOpenAndMotionModelsTests` +12、`ExternalLaunchCoordinatorTests` +10、`SingleInstanceIpcChannelTests` +9、`FluentMotionAndSmoothnessContractTests` +7、`Phase49ExternalOpenShellContractTests` +5、`Phase49TransitionsAndDialogsContractTests` +5、`ShellIdentitySpecTests` +2、`DPlayerDataPathsTests` +1，并同步演进 `LocateEntrypointsContractTests` 与 `PlaylistFilterContractTests` 的新水位/合成动画契约）。
- Release 单文件发布目录（`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish`）文件清单：
  - `D-player.exe`：`30,754,684 B`（`30.75 MB` / `29.33 MiB`）
  - `D-player.Core.pdb`：`430,352 B`
  - `D-player.pdb`：`303,664 B`
  - `appsettings.json`：`338 B`

---

## 3. 耦合审计核对

脚本：`pwsh -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 48 基线 | Phase 49 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`** |
| `M3 layer violations` | `0 violations` | **`0 violations`**（`DPlayer.Models` `in=20 out=0`；`DPlayer.Configuration` `in=8 out=1` 仅依赖 `DPlayer.Models`；`DPlayer.Views.Animation` `in=3 out=0` 纯叶子无出边；`DPlayer.Views.Dialogs` 零 `DPlayer.Views` / `DPlayer.Views.Controls` 依赖） |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 IPlaylistService / ISettingsPersistence / ITrackMetadataReader / ILibraryScannerService / ILibraryCache` | `2 / 2 / 2 / 3 / 2` | **`2 / 2 / 2 / 3 / 2`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`**（Core+WPF Top 9：`PlaylistsViewModel.cs` `588`、`PlaylistViewModel.cs` `583`、`DesktopLyricsWindowHost.cs` `578`、`ReplayGainScanWorkerPool.cs` `575`、`MainViewModel.cs` `574`、`GaplessSampleProvider.cs` `565`、`MainWindow.xaml.cs` `553`、`LibraryRefreshScheduler.cs` `549`、`SystemTrayHost.cs` `536`；关键契约水位全部达标：`MainWindow.xaml.cs` `553 <= 575`、`PlayQueueDrawer.xaml.cs` `441 <= 588`、`TrackPropertiesDialog.xaml.cs` `445 <= 450`、`LibraryAlbumDetailView.xaml.cs` `478 <= 490`（`0 diff`）、`PlaylistsViewModel.cs` `588`（`0 diff`）、`DPlayerJsonContext.cs` `24`（`0 diff`）；Phase 49 新增最大生产 C# 文件：`SingleInstanceIpcChannel.cs` `496`、`ExternalLaunchCoordinator.cs` `483`、`FluentMotion.cs` `398`、`ExternalOpenPathResolver.cs` `260`、`TactilePressBehavior.cs` `174`、`PlayQueueDrawer.Animation.cs` `170`、`TrackInfoView.Motion.cs` `159`、`MotionModels.cs` `120`、`LibraryView.Motion.cs` `116`、`ExternalOpenModels.cs` `110`、`MainWindow.Motion.cs` `86`、`MainWindow.ExternalOpen.cs` `73`、`MainViewModel.ExternalOpen.cs` `41`、`TrackPropertiesDialog.Motion.cs` `23`） |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

---

## 4. 已知边界与明确非目标

- **适用壳范围**：仅面向 Core + WPF 主壳；`D-player.WinUI` 维持冻结零改动。
- **系统关联与注册表边界**：仅幂等维护当前用户 `HKCU\Software\Classes` 下的 `ProgId`、`Applications\D-player.exe` 与 14 种后缀的 `OpenWithProgids`，不提供“抢占系统默认播放器”开关，绝不读写 `HKCU\...\FileExts\...\UserChoice` 或需要提权的 `HKLM`；测试或开发运行期设置环境变量 `DPLAYER_SKIP_SHELL_REGISTRATION` 为真值、或宿主进程名非 `D-player.exe` 时自动跳过全部注册表与快捷方式写入。
- **外部打开与歌单保护边界**：音频、`.cue` 与文件夹外部打开严格采用方案 A 隐藏队列 `"外部打开"`，不篡改、不污染任何用户现有普通/文件夹/智能歌单；仅 `.m3u/.m3u8/.pls` 播放列表文件导入新建普通歌单并自动起播首曲；无效命令行开关或不存在路径静默跳过（冷启动下退回正常断点续播，热运行下不打断当前播放）。
- **动效、无障碍与文字清晰度边界**：全部动效控制在 `80ms–280ms` 内，不引入第三方动效或 IPC NuGet 包，零 WPF `BlurEffect` / `DropShadowEffect` / `BitmapCache` 文字降级；关闭 Windows「在 Windows 中显示动画」（`SystemParameters.ClientAreaAnimation == false`）时所有动效同步直达终态；全仓模板与动态子树统一锁定 `TextHintingMode.Fixed` 并按物理设备像素对齐步进，确保 1080p 100% 及高分屏下运动中与静止后全程保持 ClearType 锐度。

---

## 5. 人工验收清单（Manual Acceptance Checklist）

- [ ] **外部文件冷/热打开与方案 A 零污染**：
  - 将单首音频、外部 `.cue`、含多层子目录的专辑文件夹分别拖放到 `D-player.exe` 图标上（覆盖冷启动与热运行双态），确认自动起播且队列来源为 `"外部打开"`，侧栏已有普通/文件夹/智能歌单曲目 100% 无新增、无篡改；
  - 在资源管理器中同时框选同一专辑目录下的 `album.cue`、`album.flac` 与 `cover.jpg` 右键「打开方式 → D-player」，确认自动忽略 `cover.jpg`、展开 `.cue` 分轨且自动去重整轨 `album.flac` 不重复入队；
  - 在资源管理器中多选 `5–8` 首音频右键「打开方式 → D-player」，确认 `150ms` 突发聚合窗口合并为单批次按序连播，不出现连续抢切音频链的杂音或丢曲；
  - 双击/打开 `.m3u8` 播放列表文件，确认导入新建普通歌单、自动唤醒主窗口展示该歌单并立即起播第 1 首；
  - 带无效开关冷启动（如 `D-player.exe --minimized`），确认照常执行上次断点续播；带有效音频冷启动（上次播放文件已被删），确认直接起播新曲且不弹旧曲缺失警告框。
- [ ] **窗口唤醒策略与 `HKCU OpenWith` 幂等性**：
  - 已有主窗口最小化或藏于系统托盘时，再次双击 `D-player.exe`（空参）确认 `0ms` 即时还原并激活主窗口；
  - 切入置顶迷你悬浮窗模式后，在资源管理器用「打开方式 → D-player」打开音频文件，确认迷你悬浮窗原位无缝切歌起播而不弹回大主窗；打开 `.m3u8` 时确认唤醒主窗；
  - 核对注册表 `HKCU\Software\Classes\DPlayer.Audio`、`DPlayer.Playlist`、`Applications\D-player.exe\SupportedTypes` 与 14 种后缀 `OpenWithProgids` 已写入且 `UserChoice` 零改动；二次启动 D-player 确认桌面图标无刷新闪烁。
- [ ] **高刷（`120Hz+`）交互动效、文字锐度与无障碍退让**：
  - 依次打开/关闭播放队列抽屉、沉浸播放页与 `GlassDock`、歌单宽窗内联过滤框与窄窗下滑过滤条（含快速连按 `Ctrl+F` / `Esc` 切换与跨阈值缩放窗口），确认无首帧卡顿、无工具栏重排抖动、展开/收起对称顺滑且静止后文字 ClearType 清晰不发虚；
  - 播放带同步歌词的曲目，观察右栏与沉浸页 `280ms` 居中滚动尾段平滑无 1px 阶梯蠕动，停稳后歌词锐利清晰；
  - 依次切换歌单 ↔ 音乐库、不同歌单、音乐库四级钻取（艺术家 ↔ 专辑纵向浮现，进详情/搜索正向推入，返回反向退回且搜索框静止）、打开各模态玻璃弹窗并切换「设置」5 页签与「曲目属性」2 页签、展开右键菜单/下拉框/底栏输出与竖向音量浮层、在深浅主题热切下观察右栏氛围光交叉淡入与封面收折、按压底栏/沉浸坞/迷你窗播控按钮体验轻弹性回弹；
  - 关闭 Windows 系统「显示动画」开关后复测上述路径，确认全部零延迟同步直达终态且无残影或元素卡在半透明态。
