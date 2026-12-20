# Phase 37 验收记录（本地歌词显示与右栏折叠封面布局 · Core + WPF，2026-12-20）

- 日期：2026-12-20
- 分支：`feat/phase37-lyrics-display`（隔离 worktree `.worktrees/phase37-lyrics-display`，基线 `master` / `353d6f7`）
- 设计：[2026-12-20-d-player-phase37-lyrics-display-design.md](./superpowers/specs/2026-12-20-d-player-phase37-lyrics-display-design.md)
- 范围：`D-player.Core`（维持 `net11.0-windows` 100% WPF-free，零新增 NuGet 包，新增 `LyricsDocument` 模型、`LyricsParser` 纯解析器、`ILyricsService` / `LyricsService` 惰性本地服务、`AppSettings.TrackInfoCoverCollapsed` 持久化契约、`LyricLineItem` 与 `PlayerViewModel.Lyrics.cs`）+ WPF 主壳（`Themes/Icons.xaml` 新增 `Icon.ChevronUp` / `Icon.ChevronDown`，`Views/Controls/TrackInfoView.xaml(.cs)` 实现外层两行保频谱 + 内层两行可折叠头部 + 双语同步歌词 + `220ms` cubic ease-out 居中滚动 + 4s 手动翻看让位 + 防隐形焦点陷阱）。
- 严格 0 diff：`D-player.WinUI/`、`Views/Controls/PlayerBar.xaml.cs`（590 LOC）、`Views/Dialogs/SettingsDialog.xaml.cs`（540 LOC）、`D-player.Core/Services/IPlaybackService.cs`（25 成员）。

---

## 1. 门禁读数

入口：`pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-20） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（1.72 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **638 通过 / 0 失败 / 0 跳过**（2.04 s） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **9 通过 / 0 失败 / 0 跳过**（9.95 s） |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（10.23 s） |

- 全量测试口径：**647 = 638 默认 + 9 真实音频**。基线 `353d6f7` 为 `614 = 605 默认 + 9 真实音频`，本阶段新增 **+33 条默认单元测试**（`638 − 605 = 33`）。
- 测试命令未传 `--nologo`（MTP 不识别该参数，会退出码 8）。

---

## 2. 新增与扩充测试清单（+33 默认用例）

| 文件 | 新增 | 覆盖内容 |
|---|---|---|
| `Tests/Models/LyricsDocumentTests.cs`（新建） | +4 | `Empty` / `HasLyrics`、`FindActiveLineIndex` 二分边界（首句前、命中、重复时间戳取末条、句间、末句后、非同步/空表）、`HasSecondaryText` |
| `Tests/Services/JsonContractParityTests.cs`（扩充） | — | `AppSettings_SourceGenMatchesReflection` 补入 `TrackInfoCoverCollapsed = true` |
| `Tests/Services/JsonSettingsPersistenceTests.cs`（扩充） | +1 | `LoadAndUpdate_TrackInfoCoverCollapsed_DefaultsFalseOnLegacyJson_AndRoundTripsTrue` |
| `Tests/Services/LyricsParserTests.cs`（新建） | +11 | 空/纯空白/仅元数据（3 组 Theory）、时间戳变体与 `>=60m` 与秒 `>=60` 拒识、多时间戳展开与稳定排序、正/负 `[offset:]` 取最后合法值与零钳制、BOM/增强 `<...>` 清洗与空行丢弃、同时间戳双语合并及 `"//"` 与重复行跳过、纯文本回退、`ParseEmbedded` 优先级与去重、内嵌 `Metadata["Offset"]` 与内嵌 LRC 文本 |
| `Tests/Services/LyricsServiceTests.cs`（新建） | +7 | UTF-8 BOM / UTF-16LE / UTF-16BE / 无 BOM UTF-8 / GBK 5 编码探测、外部 `.lrc` 优先内嵌、仅元数据 `.lrc` 回落内嵌、真实 `ATL.Track` MP3 `[offset:2000]` 往返（仅施加一次 offset → `00:08.000` / `00:13.500`）、`> 2 MB` 跳过回落、缺失/损坏/空路径零抛异常、`OperationCanceledException` 传播 |
| `Tests/ViewModels/PlayerViewModelLyricsTests.cs`（新建） | +10 | 断点续播加载后立即定位、快速切歌丢弃旧曲目结果、同路径不重载、空曲目清空、`AlbumArtBytes` 先于 `CurrentTrack`、同活动行零通知与跨行仅翻转旧/新两行、`SeekToLyricLineCommand`、`IsCoverCollapsed` 初始化不写盘与切换落盘、`CollapsedSubtitleText` 四组合及输出模式联动、空服务安全 |

- 合计新增：`4 + 1 + 11 + 7 + 10 = +33` 条默认用例（`605 + 33 = 638`）。

---

## 3. 独立静态核对、耦合审计与单文件发布

| 项 | 方法 / 命令 | 实测结果（2026-12-20） |
|---|---|---|
| 零抑制项 | 扫描手写 `.cs` / `.csproj`（排除 `bin`/`obj`/`.worktrees`/`.superpowers`） | **`SOURCE_PRAGMA_HITS=0`** |
| 受保护文件 0 diff | `git diff 353d6f7 -- D-player.WinUI/ Views/Controls/PlayerBar.xaml.cs Views/Dialogs/SettingsDialog.xaml.cs D-player.Core/Services/IPlaybackService.cs` | **`PROTECTED_DIFF_LINES=0`** |
| 耦合审计 | `pwsh -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 = 0 cycles`；`M3 = 0 violations`；`M4 IPlaybackService = 25 members`；`M6 = none`；`M5 files >600 LOC` 仍仅 4 个既有历史观察项，零新增 `> 600 LOC` 文件 |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | 退出码 `0`（**0 警告 / 0 错误**）；`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe` = **29,125,617 bytes** |

---

## 4. 实机 GUI / UIA 走查（2026-12-20，Release 单文件 EXE）

走查环境：提前备份并 SHA-256 校验 `%LOCALAPPDATA%\D-player\{settings.json,queue.json,library-cache.json}`，设置 `DPLAYER_SKIP_SHELL_REGISTRATION=1` 避免改动开始菜单快捷方式；构造 4 条临时样本（双语同步 `.lrc`、`ATL.Track` 内嵌 `[offset:2000]` MP3、非同步纯文本 `.lrc`、无歌词 WAV）。

| # | 走查项 | 实测输出 |
|---|---|---|
| 1 | 样本 1 双语同步歌词渲染（含过滤 `"//"`） | `CHECK_T1_BILINGUAL=True`（`光の中へ` / `向着光芒之中` / `Second Line Primary` 全可见） |
| 2 | 折叠封面高度释放 | `CHECK_COLLAPSE_TOGGLE=True HEIGHT_BEFORE=107 HEIGHT_AFTER=327 GAIN=220`（歌词区净增 **220px**） |
| 3 | 单击同步歌词跳转与防焦点陷阱（`Space` / `→`） | 点击 `[00:10.00]` 歌词行后按 `Space` 播放、再按 `→` 快进 5s 并暂停落盘：`POS_AFTER_RIGHT_PAUSE=15.82`（未截获快捷键） |
| 4 | 重启记忆折叠态与重新展开 | `DEBUG_PERSISTED_COLLAPSED=True`、`CHECK_RESTART_PERSISTED_COLLAPSED=True`、`CHECK_EXPAND_RESTORED=True` |
| 5 | `600×500` 最小窗口下底部 `SpectrumView` 不裁切 | 折叠态：`WIN_BOTTOM=580 SPEC_BOTTOM=488 INSIDE=True`；展开态（最紧高度）：`WIN_BOTTOM=580 SPEC_BOTTOM=488 INSIDE=True` |
| 6 | 样本 2 内嵌 `[offset:2000]` MP3 | 独立启动 `p37-t2-live.ps1` 实测 UIA 树完整呈现 `02_embedded_offset` → `EmbeddedOffsetLineOne` / `EmbeddedOffsetLineTwo`（`0:18` MP3）；注：连跑脚本第 6 项重播种子切歌因重启写盘竞争首次返回 `False`，隔离重跑已确认实际正常渲染 |
| 7 | 样本 3 非同步纯文本与样本 4 无歌词留白 | `CHECK_T3_UNSYNCED=True`、`CHECK_T4_NO_LYRICS_HIDDEN=True` |

### 4.1 用户数据按字节还原（SHA-256 校验）

走查结束后确认 `LEFTOVER_PROCESSES=0`，三份用户数据均在 `finally` 逐字节覆盖还原并通过 SHA-256 校验：

| 文件（`%LocalAppData%\D-player\`） | SHA-256 | 核对 |
|---|---|---|
| `settings.json` | `EE6F72A04ED9D7294054D9A1BF107FBD66582A98E404CD12D692F1F996ABEE48` | **MATCH=True** |
| `queue.json` | `0101AC8C12C164669E13F8A50D4076A999F8657423D3A70D5B9132146D7DCE90` | **MATCH=True** |
| `library-cache.json` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | **MATCH=True** |

---

## 5. 补充增强：同目录 `艺术家 - 曲名.lrc` 与非法字符清理变体匹配（2026-12-20）

- **背景**：真实曲库（`D:\Music`，111 个 `.lrc`）中仅 8 个与音频文件名完全一致，绝大多数音频带轨号前缀（如 `01_03_花も騒めく.flac`、`1-01 忘れられないの.flac`）而歌词文件采用 `艺术家 - 曲名.lrc` 命名，且存在 Windows 非法文件名字符（`:` / `?` 等）替换为 `_` 或删除的变体（如 `結束バンド - Re_Re_.lrc`、`Ave Mujica - Masuerade Rhapsody Reuest.lrc`）。
- **改动**：
  - `D-player.Core/Services/LyricsService.cs`（不改动 `ILyricsService` / `PlayerViewModel` / UI 视图）：扩充四级同目录候选匹配（精确同名 → `<Artist> - <Title>` / `<Artist>-<Title>` → `<Title> - <Artist>` → `<Title>`），仅打开一次 `ATL.Track` 复用标签与兜底内嵌歌词；对 `\ / : * ? " < > |` 及控制字符生成 `_` 替换、直接剔除、全角替换三种变体及空白折叠变体，严格限定于音频所在目录防路径穿越。
  - `Tests/Services/LyricsServiceTests.cs` 新增 5 条单元测试（共 12 条）：轨号前缀命中 `艺术家 - 曲名.lrc`、精确文件名优先、三种非法字符清理变体、`曲名 - 艺术家` / `曲名` 回落顺序、防路径穿越守卫。
- **验证**：
  - 真实曲库只读实测（`D:\Music` 共 18 个含 `.lrc` 目录 / 111 个 `.lrc` 文件）：**109 / 111** 全部命中 `SidecarLrc`（含 `01_03_花も騒めく.flac` 39 行、`1-01 忘れられないの.flac` 35 行、`結束バンド - Re：Re：.flac` 30 行、`Ave Mujica - Mas_uerade Rhapsody Re_uest.flac` 34 行）；剩余 2 个为独立目录 `D:\Music\Lyrics` 下的歌词与无对应音频的孤立 `ヨルシカ - 靴の花火.lrc`。
  - `tools/verify-gates.ps1 -Full -Audio` 全绿：门禁 1/3 均 0 警告 0 错误，门禁 2 **643 / 643**（+5），真实音频 **9 / 9**（合计 **652 / 652**）。
  - 耦合审计：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC`、`M6 = none`；`SOURCE_PRAGMA_HITS = 0`；受保护文件 `0 diff`。
  - Release 单文件发布：`0 警告 / 0 错误`（`29,130,737` bytes）。

---

## 6. 补充修复：平滑滚动歌词跳转时字体发虚（2026-12-20）

- **根因**：`LyricsScrollViewer` 在 `220ms` 缓动动画期间同时叠加了三个 WPF 渲染因素：（1）默认 `TextOptions.TextHintingMode="Auto"` 在逐帧移动时会临时关闭字形微调并在停止后等待冷却期才恢复；（2）浮点数 `ScrollToVerticalOffset` 未对齐物理设备像素；（3）歌词 `TextBlock` 使用元素级 `Opacity < 1.0` 降级了 ClearType。
- **改动**：
  - `Views/Controls/TrackInfoView.xaml`：在 `LyricsScrollViewer` 显式设置 `Background="{StaticResource BackgroundSecondary}"`、`UseLayoutRounding="True"`、`SnapsToDevicePixels="True"`、`TextOptions.TextFormattingMode="Display"`、`TextOptions.TextRenderingMode="ClearType"`、`TextOptions.TextHintingMode="Fixed"`、`RenderOptions.ClearTypeHint="Enabled"`，并同步在 `LyricsContentHost` 开启布局取整与像素对齐；将歌词主/副行半透明色改为预混不透明画刷（`LyricActiveSecondaryBrush` / `LyricInactivePrimaryBrush` / `LyricUnsyncedPrimaryBrush` / `LyricUnsyncedSecondaryBrush`），移除所有 `Opacity < 1.0`。
  - `Views/Controls/TrackInfoView.xaml.cs`：新增 `GetDpiScaleY()` / `SnapToDevicePixel()`，将 `TryCenterLine` 与 `OnRendering` 的每帧及终点滚动偏移按当前 DPI 对齐物理设备像素行，并跳过 `< 1e-4` 的冗余调用。
- **验证**：
  - `tools/verify-gates.ps1 -Full -Audio` 全绿：门禁 1/3 均 0 警告 0 错误，门禁 2 **643 / 643**，真实音频 **9 / 9**（合计 **652 / 652**）。
  - 耦合审计：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC`、`M6 = none`；`SOURCE_PRAGMA_HITS = 0`；受保护文件 `0 diff`。
  - Release 单文件发布：`0 警告 / 0 错误`（`29,130,737` bytes）。

---

## 7. 补充修复：歌词区悬浮叠层滚动条消除横向挤偏（2026-12-20）

- **原因**：WPF 默认 `ScrollViewer` 模板将竖向滚动条放在独立右侧列中，滚动条显现后会挤占歌词区域宽度，使歌词整体中轴线向左偏移，与上方封面和标题无法对齐。
- **改动**：`Views/Controls/TrackInfoView.xaml` 新增 `OverlayLyricsScrollViewerStyle`，让 `PART_ScrollContentPresenter` 占满 100% 宽度，将 `PART_VerticalScrollBar` 叠在右侧边缘（默认 `Opacity="0"`，鼠标悬停显露至 `0.85`、拖动时 `1.0`，保持 `Focusable="False"` / `IsTabStop="False"`）；同时将 `LyricsContentHost` 的水平内边距改为对称的 `Padding="14,24,14,36"`。
- **验证**：`tools/verify-gates.ps1 -Full -Audio` 全绿（Gate 1/3 均 0 警告 0 错误，Gate 2 **643 / 643**，音频 **9 / 9**）；耦合审计 `M2 = 0`、`M3 = 0`、`M4 = 25`、`M5` 零新增 `> 600 LOC`、`M6 = none`；`SOURCE_PRAGMA_HITS = 0`；受保护文件 `0 diff`；Release 单文件发布 **0 警告 / 0 错误**（`29,130,737` bytes）。

---

## 8. 补充修复：动态半屏上下留白保持首尾同步歌词始终垂直居中（2026-12-20）

- **原因**：`LyricsContentHost` 固定 `24px / 36px` 上下内边距，导致开头与结尾数句歌词的居中滚动目标被 `[0, ScrollableHeight]` 夹住而贴边显示。
- **改动**：`Views/Controls/TrackInfoView.xaml.cs` 新增 `UpdateLyricsVerticalPadding()`（仅在 `HasLyrics && IsSyncedLyrics` 时按 DPI 像素对齐设置上下内边距为 `max(24, ViewportHeight / 2)`；非同步纯文本与无歌词维持 `24 / 36`），并在 `OnLoaded`、`OnDataContextChanged`、`HasLyrics` / `IsSyncedLyrics`、`HandleLyricItemsChanged`、`OnLyricsScrollViewerSizeChanged` 联动刷新；同时在 `TryCenterLine` 中校验 `LyricsContentHost.IsMeasureValid && IsArrangeValid`，避免留白变更后使用旧布局坐标。
- **验证**：`tools/verify-gates.ps1 -Full -Audio` 全绿（Gate 1/3 均 0 警告 0 错误，Gate 2 **643 / 643**，音频 **9 / 9**）；耦合审计 `M2 = 0`、`M3 = 0`、`M4 = 25`、`M5` 零新增 `> 600 LOC`、`M6 = none`；`SOURCE_PRAGMA_HITS = 0`；受保护文件 `0 diff`；Release 单文件发布 **0 警告 / 0 错误**（`29,134,833` bytes）。

---

## 9. 补充修复：展开态收起封面按钮移至曲目信息底部居中（2026-12-20）

- **原因**：原右上角 `CollapseCoverButton` 叠加在专辑封面边角上，遇亮色/高饱和封面时辨识度差且破坏封面完整性。
- **改动**：
  - `Views/Controls/TrackInfoView.xaml`：将展开态头部改为两行 `ExpandedHeaderGrid`（`Row 0` 为 `ExpandedHeaderScroll` 仅显示封面与曲目信息，不再叠压按钮；`Row 1` 固定居中放置 `44×20` 轻量 `CollapseCoverButton`），并将歌词分割线上边距微调为 `16,6,16,0`。
  - `Views/Controls/TrackInfoView.xaml.cs`：在 `UpdateExpandedHeaderMaxHeight()` 中为底部收起手柄预留 `28px`，确保矮窗（`MinHeight="500"`）滚动时收起按钮不会被滚出视口且底部 `SpectrumView` 永不裁切。
- **验证**：`tools/verify-gates.ps1 -Full -Audio` 全绿（Gate 1/3 均 0 警告 0 错误，Gate 2 **643 / 643**，音频 **9 / 9**）；耦合审计 `M2 = 0`、`M3 = 0`、`M4 = 25`、`M5` 零新增 `> 600 LOC`、`M6 = none`；`SOURCE_PRAGMA_HITS = 0`；受保护文件 `0 diff`；因用户当前正在运行原 `publish\D-player.exe`（PID `142844`），Release 单文件发布已于独立临时目录验证 **0 警告 / 0 错误**（`29,134,833` bytes）。

---

## 10. 补充微调：展开态收起封面按钮与采样率行右侧平齐（2026-12-20）

- **改动**：
  - `Views/Controls/TrackInfoView.xaml`：将展开态头部简化回单层 `ExpandedHeaderScroll`，把 `CollapseCoverButton`（`24×24`，`Margin="0,0,12,0"`）移至 `SampleRateText` 同一行最右侧垂直居中齐平（与收起态 `ExpandCoverButton` 水平位置完全对齐且不压封面），同时给 `SampleRateText` 加 `40px` 左右对称边距防止长模式文本与按钮碰撞。
  - `Views/Controls/TrackInfoView.xaml.cs`：`UpdateExpandedHeaderMaxHeight()` 去掉单独底部手柄行预留的 `28px`。
- **验证**：`tools/verify-gates.ps1 -Full -Audio` 全绿（Gate 1/3 均 0 警告 0 错误，Gate 2 **643 / 643**，音频 **9 / 9**）；耦合审计 `M2 = 0`、`M3 = 0`、`M4 = 25`、`M5` 零新增 `> 600 LOC`、`M6 = none`；`SOURCE_PRAGMA_HITS = 0`；受保护文件 `0 diff`；Release 单文件直接覆盖发布 **0 警告 / 0 错误**（`29,134,833` bytes，`2026-12-20 23:01:11`）。

---

## 11. 补充增强：设置面板管理自定义歌词路径 `LyricsFolders`（2026-12-20）

- **背景**：部分歌词统一存放在独立目录（如 `D:\Music\Lyrics`）而非音频同目录。
- **改动**：
  - `D-player.Core/Configuration/AppSettings.cs` & `appsettings.json`：新增 `LyricsFolders`（`string[]`，默认空数组），补齐 `JsonContractParityTests` 与 `JsonSettingsPersistenceTests`（+1 用例）。
  - `D-player.Core/Services/LyricsService.cs`：新增可选构造参数 `ISettingsPersistence? settingsPersistence = null`（保持 `ILyricsService` 零改动，DI 自动注入单例）；查找优先级扩充为「① 音频同目录精确同名 → ② 音频同目录元数据候选 → ③ `LyricsFolders` 按序逐目录精确同名 + 元数据候选（经 `LibraryPathNormalizer.NormalizeMany` 去重、跳过不存在及同目录路径） → ④ 音频内嵌标签」。
  - `D-player.Core/ViewModels/PlayerViewModel.Lyrics.cs`：新增 `ReloadCurrentLyrics()` 供设置保存且路径变化时即时重刷当前曲目歌词。
  - `Views/Dialogs/SettingsDialog.xaml`、新建 `Views/Dialogs/SettingsDialog.LyricsFolders.cs`（partial 拆分确保 `SettingsDialog.xaml.cs` = **548 LOC < 600**）及 `SettingsDialog.xaml.cs`（4 处最小接线）：在「音乐库」下方新增「歌词路径」卡片（列表 + 添加文件夹 + 移除 + 优先级提示，取消即丢弃）。
  - 新增单元测试：+1 `JsonSettingsPersistenceTests`、+5 `LyricsServiceTests`、+1 `PlayerViewModelLyricsTests`（合计 +7，总默认单测 `643 → 650`）。
- **验证**：
  - `tools/verify-gates.ps1 -Full -Audio` 全绿：Gate 1/3 均 0 警告 0 错误，Gate 2 **650 / 650**，音频 **9 / 9**（合计 **659 / 659**）。
  - 耦合审计：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC`（`SettingsDialog.xaml.cs` = `548 LOC`）、`M6 = none`；`SOURCE_PRAGMA_HITS = 0`；受保护文件 `0 diff`。
  - Release 单文件直接覆盖发布：**0 警告 / 0 错误**（`29,138,929` bytes，`2026-12-20 23:10:34`）。

---

## 12. 补充修复：滚动模糊回归（非继承 `TextHintingMode` + 根布局取整，2026-12-20）

- **根因（双重叠加）**：
  1. WPF 中 `TextOptions.TextHintingMode` 与 `RenderOptions.ClearTypeHint` 的属性元数据均为 `Inherits = False`；此前（第 6 节）仅设在外层 `LyricsScrollViewer`，运行时子级 `PART_ScrollContentPresenter`、`LyricsContentHost` 及主/副歌词 `TextBlock` 仍处于 `VisualTextHintingMode = Auto`，导致 `220ms` 平滑滚动时 `wpfgfx` 仍会切入 `Animated` 动画模式并在停滚后保持约 1 秒冷却期。
  2. `TrackInfoView` 根元素未开启 `UseLayoutRounding="True"`；第 10 节将采样率行包入 `<Grid MinHeight="24">` 后，上方 3 行 `Ideal` 元数据文本的小数高度把 `LyricsScrollViewer` 顶边推至 `Y = 353.54px`（半像素），叠加 `Animated` 渲染模式后导致 1px 横笔画被劈成上下两行灰糊像素。
- **改动**：
  - `Views/Controls/TrackInfoView.xaml`：在根 `<UserControl>` 增加 `UseLayoutRounding="True"`；在 `OverlayLyricsScrollViewerStyle` 的 `PART_ScrollContentPresenter`、`LyricsContentHost`、`LyricPrimaryTextStyle`、`LyricSecondaryTextStyle` 显式设置 `TextOptions.TextHintingMode="Fixed"` 与 `RenderOptions.ClearTypeHint="Enabled"`（保留 `LyricsScrollViewer` 原有全部属性，未修改任何 C# 代码或受保护文件）。
- **验证**：
  - `tools/verify-gates.ps1 -Full -Audio` 全绿：Gate 1（`10.28s`）与 Gate 3 WinUI（`13.17s`）均 **0 警告 / 0 错误**，Gate 2 **650 / 650**（`2.54s`），真实音频 **9 / 9**（`13.44s`，合计 **659 / 659**）。
  - 耦合审计：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC`、`M6 = none`。
  - 视觉树与真实 GPU 截帧复测（零运行时属性覆盖，外层 `Window.UseLayoutRounding = False`）：`svY = 354.0000`、`hostY = 354.0000`；`PART_ScrollContentPresenter`、`LyricsContentHost` 与主/副歌词 `TextBlock` 均为 `Hint=Fixed / VHint=Fixed / VCT=Enabled`；`0_Static`、`1_MidScroll`、`2_Post150ms`、`3_Post1500ms` 四个采样点全部为 `sharpRows=9`、`blurryRows=0`、`max=CE`（`GPU_CHECK_PASSED=True`）。
  - Release 单文件直接覆盖发布：**0 警告 / 0 错误**（`29,138,929` bytes，`2026-12-20 23:36:11`）。

---

## 13. 补充修复：冷启动、折叠封面与切歌时同步歌词垂直居中时序（2026-12-20）

- **根因（多处 WPF 布局/滚动时序叠加）**：
  1. `ScrollViewer` 首次显示时先触发 `SizeChanged`（此时 `ActualHeight` 已就绪但 `ViewportHeight` 仍为 `0.0`），`ViewportHeight` 在随后的 `ScrollChanged` 才提交；此前 `UpdateLyricsVerticalPadding()` 仅监听 `SizeChanged` 且仅判断 `ViewportHeight > 0`，导致冷启动首曲留白卡在默认 `24 / 36`。
  2. `TryCenterLine` 未校验 `ViewportHeight` 与 `ActualHeight`、`ExtentHeight` 与 `LyricsContentHost.ActualHeight` 是否已同步提交，导致冷启动/切歌在 `ScrollableHeight == 0` 窗口期被夹成 `0.0`，折叠封面时用旧 `ViewportHeight` 误算目标。
  3. `QueueCenterLine` 在 `TryCenterLine` 成功后未注销旧的 `LayoutUpdated` 钩子，残留 `_pendingCenterIndex` 会打断新切行动画并回弹。
  4. `TryCenterLine` 中的 `!container.IsLoaded` 检查拦截了新生成的 `ItemsControl` 容器（WPF 在 `LayoutUpdated` 与 `ScrollChanged` 结束后才于 `DispatcherPriority.Loaded` 置位 `IsLoaded`，且不再触发 `LayoutUpdated`），导致冷启动与切歌首句永久挂起。
- **改动**：
  - `Views/Controls/TrackInfoView.xaml.cs`：
    - 订阅 `LyricsScrollViewer.ScrollChanged`，在 `ViewportHeightChange > 0.5` 时刷新半屏留白并重算居中，在 `ExtentHeightChange > 0.5` 时重试挂起的 `_pendingCenterIndex`；
    - `UpdateLyricsVerticalPadding()` 优先取实时 `LyricsScrollViewer.ActualHeight`（回落 `ViewportHeight`）；
    - `HandleLyricItemsChanged()` 改调 `QueueCenterLine(index, immediate: true)`；
    - `QueueCenterLine()` 成功时调用 `DetachLayoutUpdatedHook()`；
    - `TryCenterLine()` 新增 `UpdateLyricsVerticalPadding()`、`ViewportHeight vs ActualHeight` 及 `ExtentHeight vs LyricsContentHost.ActualHeight` 同步守卫，并移除多余的 `!container.IsLoaded` 拦截（保留 `ActualHeight > 0`、`IsMeasureValid && IsArrangeValid` 与 `IsAncestorOf`）。
- **验证**：
  - `tools/verify-gates.ps1 -Full -Audio` 全绿：Gate 1（`1.12s`）与 Gate 3 WinUI（`9.88s`）均 **0 警告 / 0 错误**，Gate 2 **650 / 650**（`2.38s`），真实音频 **9 / 9**（`13.36s`，合计 **659 / 659**）。
  - 耦合审计：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC`、`M6 = none`。
  - 四场景真实 `PlayerViewModel` + `TrackInfoView` 实测（`verify-lyrics-centering.ps1`，**`CENTERING_ALL_PASSED=True`**）：
    - `S1_ColdStart_Line0`：`VP=318.0`、`Pad=(159.0,159.0)`、`centerY=159.0`、`errCenter=0.00`、`off=25.0`；
    - `S2_LastLine_Idx11`：`VP=318.0`、`Pad=(159.0,159.0)`、`centerY=157.0`、`errCenter=2.00`、`off=533.0`；
    - `S3_CoverCollapsed_Idx11`：`VP=605.0`、`Pad=(303.0,303.0)`、`centerY=302.0`、`errCenter=0.50`、`off=532.0`；
    - `S4_TrackSwitch_B_Line0`：`VP=605.0`、`Pad=(303.0,303.0)`、`centerY=302.0`、`errCenter=0.50`、`off=26.0`。
  - GPU 清晰度回归校验（`verify-lyrics-crisp.ps1`）：`svY=354.0000`、`hostY=354.0000`、`Hint=Fixed / VHint=Fixed / VCT=Enabled`、`0_Static` / `1_MidScroll` / `2_Post150ms` / `3_Post1500ms` 全为 `sharpRows=9`、`blurryRows=0`、`max=CE`（`GPU_CHECK_PASSED=True`）。
  - Release 单文件打包：因用户当前正在运行 `D-player.exe`（PID `29740`），未强杀进程；已于 `%TEMP%\dplayer-publish-verify` 独立验证 **0 警告 / 0 错误**（`29,138,929` bytes，`2026-12-20 23:57:08`）并清理临时目录，待用户关闭应用后可直接覆盖 `publish\D-player.exe`。
