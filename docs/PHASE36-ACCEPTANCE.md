# Phase 36 验收记录（Windows 系统媒体集成与桌面快捷/托盘操控 · Core + WPF，2026-12-20）

- 日期：2026-12-20
- 分支：`feat/phase36-smtc-shortcuts-tray`（隔离 worktree `.worktrees/phase36-smtc-shortcuts-tray`，基线 `master` / `73f5c54`）
- 本阶段代码提交区间：`73f5c54..HEAD`（主功能 7 条 + 终审修复 1 条，补齐全量 V4 `NOTIFYICONDATAW` 976 字节结构与真机 `Shell_NotifyIconGetRect` 复验、全 0 掩码位图、`HandleTrackChanged` 封面顺序、`SystemTrayHost` UI 亲和与 `volatile _disposed`、最小化态输出错误唤出及 `TitleBar.xaml` 按钮 `Focusable="False"`）
- 本轮验收测量点：**终审修复后干净提交工作树（577 默认 + 9 真实音频 = 586 测）**
- 设计：[2026-12-20-d-player-phase36-smtc-shortcuts-tray-design.md](./superpowers/specs/2026-12-20-d-player-phase36-smtc-shortcuts-tray-design.md)
- 范围：`D-player.Core`（保持 `net11.0-windows` 100% WPF-free / WinRT-free，新增 `AppSettings.CloseToTray`、`DPlayerDataPaths.GetSingleInstanceIdentifiers`、纯函数 `WindowShortcutResolver` / `TrayTooltipFormatter`、`PlayerViewModel.SeekTo` / `SeekByOffset` / `CloseToTray` 同步与 `MainViewModel` 统一传输门面）+ WPF 主壳（`D-player.csproj` 对齐 `net11.0-windows10.0.19041.0`、零新增 NuGet 包、不开 WinForms，新增 `Views/WindowsSmtcBridge.cs` 与 `Views/SystemTrayHost.cs`，串联 `SettingsDialog`、`PlayerBar.xaml` 防隐形焦点陷阱、`MainWindow` 快捷键/托盘生命周期/后台输出错误唤出与 `App.xaml.cs` 按数据目录隔离的单实例唤醒）+ **+59 条默认单元测试**；`Views/Controls/PlayerBar.xaml.cs`（590 LOC）与冻结的 `D-player.WinUI/` 均严格保持 **0 文件改动**并过门禁 3 零警告编译。

---

## 1. 门禁读数

入口：`powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-20） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（7.88 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **577 通过 / 0 失败 / 0 跳过**（2.37 s） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **9 通过 / 0 失败 / 0 跳过**（12.23 s） |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（14.11 s） |

- 全量测试口径：**586 = 577 默认 + 9 真实音频**。Phase 35 收官基线为 `526 = 517 默认 + 9 真实音频`，本阶段新增 **+60 条默认测试**（`577 − 517 = 60`，含终审修复新增 1 条 `HandleTrackChanged` 封面顺序回归测试）。
- 测试命令未加 `--nologo`（MTP 不识别 `--nologo`，会导致退出码 8）。
- 门禁 1/3 的 0 警告是在全仓手写源码零 `#pragma warning disable` / `NoWarn` 前提下取得的（§3 核对）。

---

## 2. 新增与扩充测试清单（+60 默认用例）

| 文件 | 新增 | 用例 / 变更 |
|---|---|---|
| `Tests/Services/JsonContractParityTests.cs`（扩充） | — | `AppSettings_SourceGenMatchesReflection` 补入 `CloseToTray = true` |
| `Tests/Services/JsonSettingsPersistenceTests.cs`（扩充） | +1 默认 | `LoadAndUpdate_CloseToTray_DefaultsFalseOnLegacyJson_AndRoundTripsTrue` |
| `Tests/Configuration/DPlayerDataPathsTests.cs`（扩充） | +1 默认 | `GetSingleInstanceIdentifiers_NormalizesCaseAndSeparators_AndIsolatesDifferentDataDirectories` |
| `Tests/Models/WindowShortcutResolverTests.cs`（新建） | +49 默认 | `[Theory]` + `[Fact]` 覆盖全部键位映射（11 组）、长按连发策略（10 组）、非目标修饰键避让（6 组）、模态/菜单全阻断（10 组）、文本框/搜索框避让含 `Ctrl+←/→` 按词跳光标保护（11 组）、滑块与按钮焦点局部避让（1 组） |
| `Tests/Models/TrayTooltipFormatterTests.cs`（新建） | +2 默认 | `Format_HandlesNullTrackArtistAndArtistlessTrack`、`Format_TruncatesLongStringsSafelyWithoutSplittingSurrogatePair_AndFitsNotifyIconBuffer`（验证边界 UTF-16 代理对 `"🎵"` 不劈裂且长度 `< 128`） |
| `Tests/ViewModels/PlayerViewModelShortcutAndSettingsTests.cs`（新建） | +4 默认 | `Initialize_AndApplyDialogSettings_SyncsCloseToTrayWithoutExtraDiskWrite`、`SeekByOffset_AccumulatesRapidStepsClampsBounds_AndSkipsWhileDraggingOrUnloaded`、`SeekTo_ClampsTargetToTrackDuration_AndSkipsWhenUnloadedOrDragging`、终审回归 `HandleTrackChanged_UpdatesAlbumArtBytesBeforeRaisingCurrentTrackChanged` |
| `Tests/ViewModels/MainViewModelTransportTests.cs`（新建） | +3 默认 | `TogglePlayPause_ControlsLoadedTrack_OrFallsBackToViewedPlaylist`、`DirectionalTransportAndFallbackPlay_AreIdempotentAndCoverLibraryViewAndNegativeIndex`、`PreviousTrack_AndNextTrack_DelegateToCurrentPlaylistOnlyWhenCanExecute` |

- 合计新增：`1 + 1 + 49 + 2 + 4 + 3 = +60` 条默认用例（`517 + 60 = 577`）。

---

## 3. 独立静态核对、耦合审计与单文件发布

| 项 | 方法 / 命令 | 实测结果（`4d192f0`） |
|---|---|---|
| Core WPF/WinRT-free | 扫描 `D-player.Core/**/*.cs` 匹配 `System\.Windows\|PresentationFramework\|ICollectionView\|CollectionViewSource\|Windows\.Media` | **0 命中**（`CORE_WPF_WINRT_HITS=0`） |
| 零抑制项 | 扫描仓库手写源码（排除 `bin`/`obj`）匹配 `#pragma\s+warning\s+disable\|NoWarn` | **0 命中**（`SOURCE_PRAGMA_HITS=0`） |
| 冻结边界 0 diff | `git diff --name-only master...HEAD -- D-player.WinUI/ Views/Controls/PlayerBar.xaml.cs` | **0 文件**（`FROZEN_DIFF_COUNT=0`） |
| 耦合审计 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 = 0 cycles`；`M3 = 0 violations`；`M4 IPlaybackService = 25 members`（零膨胀）；`M6 = none`；`M5 files >600 LOC` 仍仅为既有 4 个历史观察项，零新增 `> 600 LOC` 文件 |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | 退出码 `0`（0 警告）；`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe` = **29,022,705 bytes**（约 27.68 MB，含 CsWinRT `Microsoft.Windows.SDK.NET` / `WinRT.Runtime` 投影捆绑） |

本阶段新增及修改文件行数（均严格 `< 600 LOC`）：

| 文件 | LOC |
|---|---|
| `D-player.Core/Configuration/AppSettings.cs` | 86 |
| `D-player.Core/Configuration/DPlayerDataPaths.cs` | 47 |
| `D-player.Core/Models/WindowShortcutAction.cs`（新建） | 147 |
| `D-player.Core/ViewModels/PlayerViewModel.cs` | 482 |
| `D-player.Core/ViewModels/MainViewModel.cs` | 436 |
| `Views/WindowsSmtcBridge.cs`（新建） | 406 |
| `Views/SystemTrayHost.cs`（新建） | 514 |
| `Views/Controls/TitleBar.xaml` | 47 |
| `Views/Dialogs/SettingsDialog.xaml` | 249 |
| `Views/Dialogs/SettingsDialog.xaml.cs` | 540 |
| `Views/Controls/PlayerBar.xaml` | 328 |
| `Views/MainWindow.xaml` | 87 |
| `Views/MainWindow.xaml.cs` | 451 |
| `App.xaml.cs` | 99 |

---

## 4. 实机端到端验收（2026-12-20，Windows 真实 SMTC + UIA + 托盘 + 单实例）

执行方式：在仓库外临时目录构建一次性 `net11.0-windows10.0.19041.0` STA 走查工具（走查后已删除临时目录），生成 2 首 30 秒带 64×64 PNG 内嵌封面和标签的 WAV 曲目（`Phase36 Track One` / `Phase36 Track Two`），在 `WasapiShared` 模式下启动 `bin\Debug\net11.0-windows10.0.19041.0\D-player.exe`，全程包在 `try / finally` 内。

### 4.1 走查项与实测输出

| # | 走查项 | 实测结果 |
|---|---|---|
| 1 | 走查前进程检查与启动 | `PREEXISTING_DPLAYER_PROCS=0`，成功拉起 `D-player.exe`（`PID=37784 HWND=0x4C0994`） |
| 2 | Windows SMTC 元数据与内嵌封面流 | `GlobalSystemMediaTransportControlsSessionManager` 实测检出 D-player 会话：`SMTC_METADATA_OK Title='Phase36 Track One' Artist='Phase36 Artist' Album='Phase36 Album' ThumbBytes=964` |
| 3 | Windows SMTC 远程传输控制 | 经系统会话接口依次下发 `TryPauseAsync` / `TryPlayAsync` / `TrySkipNextAsync` / `TrySkipPreviousAsync`，全部真实驱动播放器状态与切歌（`SMTC_CONTROLS_OK Pause/Play/Next/Prev verified`） |
| 4 | 主窗口快捷键与焦点防陷阱 | 实测 `Space`、`→/←`（`1.0s → 6.4s → 1.7s`）、`Ctrl+↑/↓`（`0.50 → 0.55 → 0.50`）、`Ctrl+M` 静音还原与 `Ctrl+→/←` 切歌全通；真实鼠标点击 `SeekBar` 与「下一首」按钮后再按 `Space` 与 `→` 无隐形焦点滞留（`ANTI_FOCUS_TRAP_OK`）；切到音乐库 `Ctrl+F` 聚焦搜索框后输入空格与 `Ctrl+←` 保持播放且不切歌（`SEARCH_FOCUS_GUARD_OK`） |
| 5 | 关闭到托盘、单实例唤醒与托盘退出 | `Ctrl+,` 打开 `SettingsDialog` 核对 `CloseToTrayCheckBox` 默认关闭，勾选并保存；点击标题栏 `×` 后窗口隐藏（`!IsWindowVisible`）而进程存活且 SMTC 保持 `Playing`（`CLOSE_TO_TRAY_OK`）；隐藏期间拉起第二个 `D-player.exe`（`SecondPID=81104`），新进程以 `ExitCode=0` 快速退出且原主窗自动恢复可见（`SINGLE_INSTANCE_WAKEUP_OK`）；再次点 `×` 隐藏后投递托盘左键消息恢复可见（`TRAY_LEFT_CLICK_RESTORE_OK`），随后打开深色托盘右键菜单点击「退出」干净关闭进程，落盘 `CloseToTray=True` 且窗口几何坐标为 `(140,140,920x660)`（`TRAY_EXIT_OK`） |
| 6 | 真机 Win32 V4 托盘图标注册、120 字符含 Emoji 提示词与防幽灵图标复验（终审修复后） | 验证 `Marshal.SizeOf<NotifyIconData>() == 976`（x64 V4）；启动 `D-player.exe` 后经 `Shell_NotifyIconGetRect` 返回 `HR=0x00000000 RECT=(1476,1048,1500,1080)` 实证通知区域真实图标在线；经 `NIM_MODIFY` 写入 120 字符含末尾 `🎵` Emoji 提示词返回 `True`；退出进程后 `Shell_NotifyIconGetRect` 返回 `HR=0x80004005`（零幽灵图标） |

### 4.2 用户数据保护与按字节还原（SHA-256 校验）

走查前后均确认 `LEFTOVER_PROCESSES=0`；三份 `%LocalAppData%\D-player\` 用户配置已在 `finally` 逐字节覆盖还原并完成 SHA-256 校验：

| 文件（`%LocalAppData%\D-player\`） | 还原校验 SHA-256 | 核对 |
|---|---|---|
| `settings.json` | `EED9B67DAAB1F47A0061C48224E746FE93F8693C3FC300E086670FD996BC7665` | **MATCH=True** |
| `queue.json` | `1C1E8460BAC26B8460378ECC5879B14D3D1DDADF50AEF09F9AB0BF478E04D6FC` | **MATCH=True** |
| `library-cache.json` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | **MATCH=True** |

---

## 5. 补充修复：Windows 11 SMTC 媒体卡片显示“未知应用”与可执行图标缺失（2026-12-20）

- **根因**：未打包 `D-player.exe` 未设置显式 AUMID（`SourceAppUserModelId` 回退为 `D-player.exe`）、`shell:AppsFolder` 下无对应开始菜单快捷方式（`SHCreateItemFromParsingName` 返回 `0x80070002`；本机实测仅写 `HKCU\Software\Classes\AppUserModelId` 仍返回 `0x80070002`），且 `D-player.csproj` 缺少 `<ApplicationIcon>`。
- **改动**：
  - 新增 `Assets/D-player.ico`（复用 `Icon.MusicNote` 紫底 `#7C3AED` 圆角矢量渲染 `16/24/32/48/64/128/256` 7 帧 PNG ICO，15,229 bytes），在 `D-player.csproj` 配置 `<ApplicationIcon>`。
  - 新增纯逻辑 `D-player.Core/Configuration/ShellIdentitySpec.cs` 与 25 条单元测试 `Tests/Configuration/ShellIdentitySpecTests.cs`（覆盖 AUMID/显示名常量、可注册路径判断、环境变量跳过开关与快捷方式幂等更新判定）。
  - 新增纯 P/Invoke + 手写 COM 接口 `Views/WindowsShellIdentity.cs` 并在 `App.xaml.cs`（单实例守卫之后、窗口与 SMTC 创建之前）调用：绑定显式 AUMID `DPlayer.Desktop`，幂等维护 `HKCU\Software\Classes\AppUserModelId\DPlayer.Desktop`（`DisplayName = D-player`）与 `%APPDATA%\Microsoft\Windows\Start Menu\Programs\D-player.lnk`（含 `PKEY_AppUserModel_ID`）。
- **验证**：
  - `tools/verify-gates.ps1 -Full -Audio` 全绿：门禁 1/3 均 0 警告 0 错误，门禁 2 **602/602**，真实音频 **9/9**（合计 **611/611**）。
  - 耦合审计：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC`、`M6 = none`；源码 `#pragma warning disable` / `NoWarn` 0 命中；`D-player.WinUI/` 与 `Views/Controls/PlayerBar.xaml.cs` 0 diff。
  - `ExtractIconExW`：Debug EXE `Count=1, Extracted=2, LargeOk=True, SmallOk=True`；Release 单文件发布 0 警告（`29,060,593` bytes，`RELEASE_ICON_COUNT=1`）。
  - 实机验证：`D-player.lnk` COM 回读 `TargetPath`/`IconPath`/`IconIndex=0`/`AUMID=DPlayer.Desktop` 全对；`HKCU` `DisplayName=[D-player]`；`shell:AppsFolder\DPlayer.Desktop` 返回 **`HR=0x00000000 Name=[D-player]`**；`Get-StartApps` 含 `D-player` / `DPlayer.Desktop`；活跃 SMTC 会话 `SourceAppUserModelId=[DPlayer.Desktop]`；二次启动 `D-player.lnk` 的 `LastWriteTimeUtc` 未变（幂等）；三份 `%LocalAppData%\D-player\` JSON 全量 SHA-256 还原且 `LEFTOVER_PROCESSES=0`。

---

## 6. 补充增强：应用内快捷键总表与悬停提示（2026-12-20，方案一）

- **设计稿**：[2026-12-20-d-player-shortcut-discoverability-design.md](./superpowers/specs/2026-12-20-d-player-shortcut-discoverability-design.md)
- **改动**：
  - `D-player.Core/Models/WindowShortcutAction.cs` 新增不可变只读模型 `ShortcutHintItem` / `ShortcutHintGroup` 与同源静态目录 `WindowShortcutCatalog.Groups`（播放控制 + 导航与列表共 11 项，含硬件多媒体键与 `Esc`/`Enter`/`Delete`）。
  - `Tests/Models/WindowShortcutCatalogTests.cs` 新增 3 条防漂移单元测试，断言除 `None` 外每个 `WindowShortcutAction` 恰好出现一次且无空文案。
  - 纯 XAML 接线：`Views/Dialogs/SettingsDialog.xaml` 底部新增 `x:Static` 绑定的深色「快捷键」卡片与键帽样式；`Views/Controls/PlayerBar.xaml` 补齐 `上一首 (Ctrl+←)`、`播放 / 暂停 (Space)`、`下一首 (Ctrl+→)`、`静音 / 取消静音 (Ctrl+M)`（窄窗 `< 685px` 音量条折叠时通过 `DataTrigger` 自动禁用 `ToolTip`）；`Views/Controls/LibraryView.xaml` 补齐 `搜索艺术家、专辑或曲目 (Ctrl+F)`。`SettingsDialog.xaml.cs`（540 LOC）、`PlayerBar.xaml.cs`（590 LOC）与 `D-player.WinUI/` 均保持 **0 行改动**。
- **验证**：
  - `tools/verify-gates.ps1 -Full -Audio` 全绿：门禁 1/3 均 0 警告 0 错误，门禁 2 **605/605**，真实音频 **9/9**（合计 **614/614**）。
  - 耦合审计：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC`、`M6 = none`；源码 `#pragma warning disable` / `NoWarn` 0 命中。
  - Release 单文件发布：`0 警告 / 0 错误`（`29,071,345` bytes）。
  - 真机 UIA 验证：主窗口 `PlayerBar` 5 个按钮 `HelpText` 全命中；点击「设置」后弹窗 `Text` 节点检出「快捷键」「播放控制」「导航与列表」及全部 11 组键帽文案（`SETTINGS_SHORTCUTS_ALL_FOUND=True`）；三份 `%LocalAppData%\D-player\` JSON 全量 SHA-256 还原，`LEFTOVER_PROCESSES=0`。
