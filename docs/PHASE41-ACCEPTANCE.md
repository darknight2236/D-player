# Phase 41 验收记录（Aero × Fluent 视觉重构与双主题系统 · Core + WPF，2026-12-25）

- **日期**：2026-12-25
- **分支**：`feat/phase41-visual-refactor`（隔离 worktree `.worktrees/phase41-visual-refactor`，基线 `master`）
- **范围（Wave 1–4）**：
  - **Core 模型与设置**：新增 `AppThemeMode` / `AppThemeModes`（`Dark` / `Light` / `System` 三态映射）与纯函数 `AlbumAccentColorCalculator`；`AppSettings` 新增 `ThemeMode` 与 `EnableAcrylicBackdrop`，保持 `D-player.Core` 为 `net11.0-windows` 且 100% WPF-free & WinRT-free。
  - **主题令牌与双色板**：建立 `Themes/Tokens.xaml`、`Themes/Palettes/DarkTwilight.xaml`（暮紫琉璃）与 `Themes/Palettes/LightFrost.xaml`（霜紫晴璃），同步更新 `Fonts.xaml`、`Controls.xaml`、`ListStyles.xaml` 与 `Icons.xaml`；全部色板引用走 `DynamicResource` 以支持运行时原地热替换，剔除全部半透模板内的 `ClearTypeHint="Enabled"`。
  - **运行时材质与氛围采样**：新增 `DPlayer.Views.Theming`（`ThemeManager`、`WindowBackdropHelper`、`AlbumAccentSampler`），支持 Win11 原生 `DWMSBT_TRANSIENTWINDOW` 亚克力透窗、原生圆角/边框着色、系统暗/浅跟随、不透明分层渐变回落、封面 24px 解码氛围光 + 32 项 LRU 缓存。
  - **全视图与弹窗焕新**：重做 `TitleBar`、`MainWindow`、`PlayerBar`（通栏吸底玻璃底座 + 46px 紫罗兰宝石球 + 中央胶囊播控坞 + 600/715/850 三档零碰撞）、`PlaylistsSidebarView`、`PlaylistView`、`PlayQueueDrawer`、`LibraryView`（圆角封面 + 快捷播放球 + 完整高度可命中 `SearchBox`）、`LibraryAlbumDetailView`（一体化 Hero 头部氛围光 + 分碟列表）、`TrackInfoView`（专辑氛围光 + 半透歌词渐隐）、自适应双色 `SpectrumView`、`ReplayGainScanBanner` 及 5 个模态弹窗（`SettingsDialog` 新增顶部实时预览「外观」区块与取消回滚，`EqualizerDialog` / `PromptDialog` / `ConfirmDialog` / `AddToPlaylistDialog` 统一玻璃化）。
  - **Wave 4 实机走查修复（含 Round 1 审查收敛）**：在 `WindowBackdropHelper.TryApplyAcrylic` 中针对 `isDialog == false` 且 `WindowChrome.UseAeroCaptionButtons == false` 的 Win11 亚克力主窗口，**仅在 `DwmSetWindowAttribute(DwmwaSystemBackdropType, DWMSBT_TRANSIENTWINDOW)` 返回 `S_OK` 之后**清除 `WS_SYSMENU` 并以 `ConditionalWeakTable<Window, object>` 无泄漏跟踪；回落 `ApplySolidFallback`（或 `isDialog == true`）时对称恢复 `WS_SYSMENU`，既彻底消除透过半透标题栏的原生 `— □ ×` 幽灵字形，又保证亚克力开关切换/取消回滚与冷启动状态 100% 一致且 5 个弹窗保留完整 `WS_SYSMENU`（Win11 `build 26300` 实测 `SetWindowThemeAttribute(WTA_NONCLIENT)` 无法抑制原生字形，详见 §4）。
- **严格 0 diff 与零新增包**：`D-player.WinUI/`（0 文件改动）、0 新增 NuGet `<PackageReference>`、0 新增 `#pragma warning disable` / `<NoWarn>` 抑制。

---

## 1. 门禁与静态约束核对

| 项 | 方法 / 命令 | 实测结果（2026-12-25，最终代码） |
|---|---|---|
| 门禁 1 | `pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full`（Gate 1） | **0 警告 / 0 错误**（2.18 s） |
| 门禁 2（默认） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **817 通过 / 0 失败 / 0 跳过**（3 s 739 ms） |
| 真实音频 | `dotnet test D-player.slnf -c Debug --no-build -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（13 s 241 ms） |
| 门禁 3（WinUI） | `verify-gates.ps1 -Full`（Gate 3） | **0 警告 / 0 错误**（10.32 s）；`git diff master..HEAD -- D-player.WinUI/` = **0 文件** |
| Release 发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true --nologo -v q` | **0 警告 / 0 错误**；产物 `bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe`（`29,558,769 B`） |
| 零新包 / 零新抑制 | `git diff master..HEAD` 扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0** |

- 全量测试口径：**826 = 817 默认 + 9 真实音频**。较基线 `master`（Phase 40，`788 = 779 + 9`）净增 **+38 条默认单元测试**（含 Wave 4 增补的 `ThemePaletteParityTests.AllViews_UseDynamicResourceForPaletteBrushes` 全视图 `DynamicResource` / `GradientStop` / `ClearTypeHint="Enabled"` 守卫）。

---

## 2. 耦合审计核对

脚本：`pwsh -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 40 基线 | Phase 41 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`** |
| `M3 layer violations` | `0 violations` | **`0 violations`** |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 ITrackMetadataReader` | `2 members` | **`2 members`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`** |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

新增命名空间 `DPlayer.Views.Theming` 仅依赖 `DPlayer.Models`（`in=3 out=1`），`M5 top-10 LOC` 最高 Core/WPF 文件仍为 `GaplessSampleProvider.cs`（`563 LOC`），`WindowBackdropHelper.cs` Round 1 修复后为 `280 LOC`。

---

## 3. 隔离 WPF STA 六项回归校验

在独立 STA 进程中以纯 `System.Windows.Application` 加载 `Themes/{Tokens,Palettes/DarkTwilight,Fonts,Controls,ListStyles,Icons}.xaml`（链接工作树两份色板 XAML 供 `ThemeManager` 相对 URI 热换，**绝不实例化 `DPlayer.App`**）：

| # | 校验项 | 实测结果 |
|---|---|---|
| 1 | 深色全视图零异常实例化（11 个视图：`TitleBar`、`PlayerBar`、`PlaylistsSidebarView`、`PlaylistView`、`LibraryView`、`LibrarySearchView`、`LibraryAlbumDetailView`、`TrackInfoView`、`PlayQueueDrawer`、`SpectrumView`、`AppearanceSettingsSection`） | `STA_CHECK_1_ALL_VIEWS_DARK=PASS (11 views instantiated with 0 resource exceptions)` |
| 2 | 深 → 浅实时热切零残留（`ForegroundPrimary` / `AccentPrimary` / `PlayerBar` / `PlaylistView` & `PlayQueueDrawer` 活跃曲前景 / `SpectrumView` 渐变套组） | `STA_CHECK_2_HOT_SWAP=PASS (fg #EFF1FA->#1D1E2C, accent #A98CFF->#6F42E8, PlayerBar/PlaylistView/PlayQueueDrawer/SpectrumView all updated live)` |
| 3 | `PlayerBar` `600 / 715 / 850px` 三档零碰撞几何断言（`TransportDockBorder` 右边界与 `MuteButton` 左边界间距） | `STA_CHECK_3_PLAYERBAR_GEOMETRY=PASS (600px:dockR=423.0,muteL=450.0,gap=27.0px \| 715px:dockR=497.5,muteL=509.0,gap=11.5px \| 850px:dockR=577.0,muteL=582.0,gap=5.0px)` |
| 4 | `AlbumAccentSampler`（彩色 PNG / 纯白 PNG / 损坏字节 / `null` 及 LRU 命中同一实例） | `STA_CHECK_4_ALBUM_ACCENT_SAMPLER=PASS (colored=RadialGradient+cached, white/corrupt/null=DefaultAmbientGlowBrush, all frozen)` |
| 5 | `SettingsDialog` 实时预览与取消关闭回滚 | `STA_CHECK_5_SETTINGS_ROLLBACK=PASS (Dark/Acrylic=true -> preview Light/Acrylic=false -> cancel close -> rolled back to Dark/Acrylic=true)` |
| 6 | `WindowBackdropHelper` `WS_SYSMENU` 对称恢复与弹窗豁免 | `STA_CHECK_6_SYSMENU_SYMMETRY=PASS (startFb=True, mainAcrylicOn=False, restoredOnFb=True, dialogAcrylicOn=True)` |
| 总结 | 最终代码复跑 | **`PHASE41_STA_ALL_PASSED=True`** |

---

## 4. 实机 Release 16 张双色 / 回落截屏走查

走查产物：`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe`（`DPLAYER_SKIP_SHELL_REGISTRATION=1`，显示环境 `1920×1080` / 96 DPI / `WorkArea.Bottom = 1048`）。全部 16 张最终截图均经 `read_file` 逐张人工审视：

| 文件名 | 场景 | 尺寸 | 复验结果 |
|---|---|---:|---|
| `01-dark-playlist.png` | 深色 · 歌单页 + 歌词 + 底栏玻璃坞 | `1180×760` | 通过（底栏无黑缝、宝石球高光与光学居中正常、无幽灵标题栏按钮） |
| `02-dark-albums.png` | 深色 · 专辑网格圆角封面 | `1180×760` | 通过（全圆角无 90° 溢出、CJK 无裁切） |
| `03-dark-album-detail.png` | 深色 · 专辑详情 Hero 头部氛围光 | `1180×760` | 通过（Hero 卡片、`专辑` 徽章、`Disc 1 / Disc 2` 清晰） |
| `04-dark-artists.png` | 深色 · 艺术家列表 | `1180×760` | 通过 |
| `05-dark-queue-drawer.png` | 深色 · 播放队列磨砂抽屉 | `1180×760` | 通过 |
| `06-dark-settings.png` | 深色 · 设置弹窗（含外观区块） | `420×660` | 通过（无白边、无幽灵 `×`、无裁切） |
| `07-dark-equalizer.png` | 深色 · 均衡器弹窗 | `480×400` | 通过（无白边、无幽灵 `×`、11 根滑块清晰） |
| `08-dark-maximized.png` | 深色 · 最大化态 | `1920×1048` | 通过（四边严丝合缝贴合 `WorkArea`，无顶白线、无底边留白、无幽灵按钮） |
| `09-dark-narrow-600.png` | 深色 · `600px` 窄窗态 | `600×520` | 通过（底栏播控坞与右侧工具栏零碰撞，间距充足） |
| `10-light-playlist.png` | 浅色 · 歌单页 + 歌词 | `1180×760` | 通过（零深色残留、对比度清晰、无幽灵按钮） |
| `11-light-albums.png` | 浅色 · 专辑网格圆角封面 | `1180×760` | 通过（悬停快捷播放球锐利、圆角无溢出） |
| `12-light-album-detail.png` | 浅色 · 专辑详情 Hero 头部氛围光 | `1180×760` | 通过 |
| `13-light-queue-drawer.png` | 浅色 · 播放队列抽屉 | `1180×760` | 通过 |
| `14-light-settings.png` | 浅色 · 设置弹窗 | `420×660` | 通过（无白边、开关清晰、无深色残留） |
| `15-dark-fallback.png` | 深色 · 关闭亚克力纯色回落 | `1180×760` | 通过 |
| `16-light-fallback.png` | 浅色 · 关闭亚克力纯色回落 | `1180×760` | 通过 |

### 走查发现与就地修复（含 Round 1 探针与权衡说明）
- **已修复 — Win11 亚克力标题栏透出原生幽灵 `— □ ×` 按钮**：初轮 4× 放大检查在 `01` / `08` / `10` 右上角发现 Win11 `build 26300` 在 `SingleBorderWindow` + `GlassFrameThickness=-1` + `DWMSBT_TRANSIENTWINDOW` 下仍绘制原生标题栏字形，穿透半透标题栏形成重影。
  - **非破坏探针结果（Win11 `build 26300`）**：实测 `uxtheme.dll` `SetWindowThemeAttribute(WTA_NONCLIENT)`（包括 `NODRAWCAPTION|NODRAWICON|NOSYSMENU`、`WTNCA_VALIDBITS`、仅 `NOSYSMENU` 以及置于 `DwmSetWindowAttribute` 前/后）全部返回 `S_OK` 且保持 `hasSysMenu=True`，但**均无法抑制原生幽灵 `— □ ×` 字形**；`GlassFrameThickness=(0,0,0,1)` 则会直接关闭 DWM 亚克力使底色变死黑。
  - **最终机制（Round 1 对称 + 最小作用域）**：在 [WindowBackdropHelper.cs](../Views/Theming/WindowBackdropHelper.cs) 中增加 `bool isDialog = false`（[ThemeManager.cs](../Views/Theming/ThemeManager.cs) 传入 `isDialog`），**仅在 `DwmSetWindowAttribute(DwmwaSystemBackdropType, DWMSBT_TRANSIENTWINDOW)` 返回 `S_OK` 之后**、且 `!isDialog` 且 `UseAeroCaptionButtons=false` 时清除 `WS_SYSMENU`，并以 `ConditionalWeakTable<Window, object>` 记录；回落 `ApplySolidFallback`（或 `isDialog=true`）时对称恢复 `WS_SYSMENU`。
  - **实机验证与透明权衡**：
    - `MAIN_ACRYLIC_ON_SYSMENU=False`、`MAIN_FALLBACK_SYSMENU=True`；`SettingsDialog`（深/浅）与 `EqualizerDialog` 均为 `hasSysMenu=True`；
    - 最小化/还原（`minimized=True restored=True`）与 `Alt+F4`（`exited=True exitCode=0`）均正常；4× 放大复查主窗 `01` / `08` / `10` 确认幽灵按钮 100% 清零；
    - **已知权衡**：主窗在启用亚克力期间移除 `WS_SYSMENU` 会禁用 `Alt+Space` 系统菜单、自定义标题栏原生右键菜单及任务栏 `Shift+Right-Click` 经典菜单；关闭亚克力回落纯色后自动恢复。
    - **非阻塞细节（深色弹窗 4× 放大观察）**：因 5 个弹窗保留 `WS_SYSMENU`，在 4× 放大下 `DarkTwilight` 的 `SurfaceElevatedBackground` 顶色 `#F0181A2C`（94.1% 不透明）后方可隐约看到极淡（~5%）原生 `×` 轮廓，1× 正常视距肉眼不可见（浅色 `#F5FAFAFF` 基本不可辨）。若后续希望连 4× 像素级也归零，可考虑将 `SurfaceElevatedBackground` 顶部 alpha 调至 `0xFF`。
- **非阻塞记录 — 最大化截图底边说明**：`DWMWA_EXTENDED_FRAME_BOUNDS` 在最大化态返回 `B=1056`，而本机 `WorkArea.Bottom=1048`；像素采样确认播放器底栏玻璃铺满至 `y=1047`，初轮截图 `1048..1055` 露出的 8px 为桌面区域而非窗口留白，复验脚本已按 `WorkArea.Bottom` 钳制取样。
- **非阻塞记录 — `600px` 极限窄窗列宽**：默认固定 `Sidebar=160px` 与 `TrackInfo=220px` 时，中间曲目列表仅余约 `210px`，标题列以省略号收起，用户可通过拖拽分割条或拉宽窗口恢复；本阶段底栏零碰撞达标，未擅自调整主窗默认分栏比例。

---

## 5. 用户数据逐字节还原（SHA-256 校验）

`SHA256_RESTORE_ALL_MATCH=True origCount=4 restoredCount=4 LEFTOVER_PROCESSES=0`

| 文件（`%LocalAppData%\D-player\`） | 备份前 SHA-256 | 还原后 SHA-256 | 核对 |
|---|---|---|---|
| `library-cache.json` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | **match=True** |
| `queue.json` | `2CF4006C8A531BE1D4C9AE064C79C3253CF60A018D5B2BA4DEA2B1C67D902B8F` | `2CF4006C8A531BE1D4C9AE064C79C3253CF60A018D5B2BA4DEA2B1C67D902B8F` | **match=True** |
| `replaygain-cache.json` | `8E0846C4FF440758BE7B03372A2FF3886CA5932058268F11C501033C16868490` | `8E0846C4FF440758BE7B03372A2FF3886CA5932058268F11C501033C16868490` | **match=True** |
| `settings.json` | `1145D899F52E3CFD71218BA8E1DB05BFE070585C4C06014216C0F238888DDDAA` | `1145D899F52E3CFD71218BA8E1DB05BFE070585C4C06014216C0F238888DDDAA` | **match=True** |
