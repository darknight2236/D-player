# Phase 38 验收记录（正在播放队列抽屉与临时插队 · Core + WPF，2026-12-23）

- **日期**：2026-12-23
- **分支**：`feat/phase38-play-queue`（隔离 worktree `.worktrees/feat-phase38-play-queue`，基线 `master` / `e181cae`）
- **设计**：[2026-12-22-d-player-phase38-play-queue-design.md](./superpowers/specs/2026-12-22-d-player-phase38-play-queue-design.md)
- **范围**：
  - `D-player.Core`（维持 `net11.0-windows` 100% WPF-free，零新增 NuGet 包）：向后兼容的 `QueueState` 加法持久化字段（`UpNextItems` / `ActiveUpNextPath`）、`JsonPlaylistService` 孤立插队态保留、`PlaylistsViewModel.UpNext.cs` + `PlaylistsViewModel.UpNext.Gapless.cs`（双令牌 `_playbackEpoch` / `_playToken` 并发仲裁、UpNext 状态机、容器级 `NextTrackCommand` / `PrevTrackCommand` 统一口径、孤立态无缝预装与自然推进）、`PlaylistViewModel.Gapless.cs`（`GaplessCandidate` 同路径来源区分、`CancelGaplessForExternalPlay`、`RepeatOne` 插队自循环、删锚点后顺接 `Queue[0]`）、`MainViewModel` 抽屉状态/传输门面/UpNext 元数据回填与 `ActiveUpNextPath` 断点续播、`LibraryViewModel` 插队转发、`WindowShortcutAction`（`Ctrl+L` / `Esc` 与 `WindowShortcutCatalog` 同步）。
  - WPF 主壳：`Themes/Icons.xaml`（`Icon.PlayQueue`）、`Themes/Controls.xaml`（全应用共享 `DarkContextMenuStyle` / `DarkMenuItemStyle` / `DarkMenuSeparatorStyle`）、`PlayerBar.xaml` + `PlayerBar.Layout.cs`（第 6 枚带激活高亮与 UpNext 胶囊计数徽标的队列按钮、三档窄窗零碰撞布局）、`PlayQueueDrawer.xaml(.cs)` + `PlayQueueDrawer.DragDrop.cs`（窗口内右锚定覆盖抽屉）、`MainWindow.xaml(.cs)`（快捷键与主窗体焦点归还）、`PlaylistView` + `PlaylistView.ContextMenu.cs`、`LibraryView` + `LibraryView.QueueMenu.cs`（三端插队期 `▶` 熄灭对齐与全场景深色右键插队菜单）、`WindowsSmtcBridge.cs`。
- **严格 0 diff**：`D-player.WinUI/`、`D-player.Core/Services/IPlaybackService.cs`（25 成员）、`Views/Dialogs/SettingsDialog.xaml(.cs)`。

---

## 1. 门禁读数

入口：`pwsh -NoProfile -Command '.\tools\verify-gates.ps1 -Full -Audio'`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-23） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（3.68 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **679 通过 / 0 失败 / 0 跳过**（2.21 s） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **9 通过 / 0 失败 / 0 跳过**（9.16 s） |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（11.62 s） |

- 全量测试口径：**688 = 679 默认 + 9 真实音频**。基线 `e181cae` 为 `659 = 650 默认 + 9 真实音频`，本阶段净增 **+29 条默认单元测试**（`679 − 650 = 29`）。

---

## 2. 新增与扩充测试清单（+29 默认用例）

| 文件 | 新增 | 覆盖内容 |
|---|---|---|
| `Tests/Services/JsonContractParityTests.cs`（扩充） | — | `QueueState_SourceGenMatchesReflection` 补入 `UpNextItems` 与 `ActiveUpNextPath` 反射/源生成逐字节一致性校验 |
| `Tests/Services/JsonPlaylistServiceTests.cs`（扩充） | +4 | 旧版 v3 缺失新字段兼容、`UpNextItems`/`ActiveUpNextPath` 往返、孤立活跃插队保留空 `CurrentPlaylistId`、空歌单仅有 `UpNextItems` 不回退 `Seed()` |
| `Tests/ViewModels/PlayQueueUpNextTests.cs`（新建） | +10 | `EnqueueNext`/`EnqueueLast` 顺序与 `UpNextBadgeText`（0/4/99/100→99+）及 `LibraryViewModel` 转发、拖拽/移除/清空不打断播放、温和双击保留前序插队曲、Repeat × Shuffle × TrackEnded/Next 真值表、播插队曲 Prev 回锚点或重播、统一 `CanNextTrack`/`CanPreviousTrack` 口径、双令牌并发隔离（非活跃歌单与锚点删除不取消在途插队曲，新播抢占旧播）、`RemovePlaylist` 单/多歌单分支统一停播并保留 `UpNext`、连续 3 次失败停播与单次失败回落原歌单、水化过滤/元数据回填/可编辑态判定 |
| `Tests/ViewModels/PlayQueueGaplessTests.cs`（新建） | +9 | 插队即时替换预装与无缝消费不移动锚点、同路径插队与原歌单下一首防去重误判、插队耗尽无缝回落原歌单并清态、删锚点后预装 `Queue[0]`、`RepeatOne` 插队曲自循环不消费 `UpNext`、`PlayLibraryTracksAsync` 切专辑批前清态无多余预装、`PlayUpNext` 读标签窗口阻断迟到 `GaplessTransitioned`、孤立态无缝预装与过渡、删除活跃歌单立即取消在途 `ArmCandidateAsync` 防止覆盖孤立态预装 |
| `Tests/ViewModels/PlaybackResumeTests.cs`（扩充） | +3 | 断点续播命中 `ActiveUpNextPath` 无弹窗加载封面并保留锚点、孤立插队态重启保留 `CurrentPlaylistId == ""` 并定位续播、启动阶段音乐库缓存优先 + 读取器兜底回填 `UpNext` 元数据 |
| `Tests/ViewModels/MainViewModelTransportTests.cs`（扩充） | +2 | `TogglePlayQueueCommand` / `ClosePlayQueue` 抽屉状态切换、`TogglePlayPauseCommand` 与 `NextTrack` 在空歌单仅含 `UpNext` 时兜底起播与推进 |
| `Tests/Models/WindowShortcutResolverTests.cs` & `WindowShortcutCatalogTests.cs`（扩充） | +1 | `Ctrl+L` 与 `Esc` 解析规则（含搜索框聚焦态开抽屉时 `Esc` 优先关闭抽屉不穿透、连发/模态阻断），以及 `WindowShortcutCatalog` 含 `Ctrl + L` 且与枚举双向零漂移 |

---

## 3. 静态核对与耦合审计

| 项 | 方法 / 命令 | 实测结果（2026-12-23） |
|---|---|---|
| 零抑制项 | 全仓手写 `.cs` / `.csproj` 扫描（排除 `bin`/`obj`/`.worktrees`） | `#pragma warning disable = 0`、`<NoWarn> = 0` |
| 冻结 WinUI 零改动 | `git diff --name-only e181cae -- D-player.WinUI/` | **0 files** |
| 耦合审计 | `.\tools\coupling-audit\Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 = 0 cycles`；`M3 = 0 violations`；`M4 IPlaybackService = 25 members`；`M5` 零新增 `> 600 LOC` 文件；`M6 = none` |
| 关键新建/改动文件行数 | `PlaylistsViewModel.UpNext.cs` (562)、`PlaylistsViewModel.UpNext.Gapless.cs` (228)、`PlayerBar.xaml.cs` (563)、`PlayerBar.Layout.cs` (82)、`PlayQueueDrawer.xaml.cs` (430)、`PlayQueueDrawer.DragDrop.cs` (157)、`PlaylistView.xaml.cs` (571)、`PlaylistView.ContextMenu.cs` (73)、`LibraryView.xaml.cs` (524)、`LibraryView.QueueMenu.cs` (41)、`MainWindow.xaml.cs` (496) | **全部 `<= 600 LOC`** |

---

## 4. 实机 WPF GUI / UIA 走查（2026-12-23）

走查环境：提前备份 `%LOCALAPPDATA%\D-player\{settings.json,queue.json,library-cache.json}` 并记录原始 SHA-256，设置 `DPLAYER_SKIP_SHELL_REGISTRATION=1` 避免改动开始菜单快捷方式，使用真实编译的 WPF 进程配合 UIAutomation 与 `PostMessageW` 走查（结束后逐字节还原用户数据并核对 SHA-256）。

| # | 走查项 | 实测输出 |
|---|---|---|
| 1 | `600×500` / `800×650` / `1000×720` 三档 `PlayerBar` 6 枚传输键与右侧功能区零重叠 | `600×500`: `Gap=26, Pass=True`；`800×650`: `Gap=60, Pass=True`；`1000×720`: `Gap=88, Pass=True` |
| 2 | 持久化恢复 `UpNext` 徽标与已保存歌单抽屉只读态 | `Badge=2, Title=True, UpNextHeader=True, ReadOnlyBadge=True, Header=True, ClearHidden=True` |
| 3 | 抽屉内温和播放第 2 首插队曲与行末 `×` 直接移除 | `CountBefore=2, NowTitle='03_Gamma', PillVisible=True, BadgeAfterGentle=1`；移除后 `BadgeGone=True` |
| 4 | `Esc` 快捷键与关闭按钮收起抽屉 | `Esc=True, CloseBtn=True` |
| 5 | 音乐库搜索框聚焦填 `"Alpha"` 后打开抽屉再按 `Esc` 不穿透清空搜索 | `NavOk=True, Before='Alpha', DrawerOpened=True, DrawerClosed=True, After='Alpha', Preserved=True` |
| 6 | 临时音乐库播放队列在抽屉中呈可编辑态且无确认清空 | `ClearBtnVisible=True, ReadOnlyHidden=True, HeaderOk=True, RowRemoveVisible=True, ClearedToEmpty=True` |
| 7 | 实机走查发现并同步修复的 3 处 WPF 运行时问题 | ① `Style.Setter` 内嵌事件菜单导致 BAML `connectionId` 错位 → 迁至 `ItemTemplate` 透明根 `Border`；② `PlaylistView` 补齐 `HorizontalContentAlignment="Stretch"` 拉满整行右键命中区；③ 抽屉开关焦点清理改为 `Keyboard.Focus(this)` 归还主窗体防止 `PreviewKeyDown` 断链 |

### 用户数据按字节还原（SHA-256 校验）

走查结束后确认 `LEFTOVER_PROCESSES=0`，三份真实用户数据全部逐字节还原通过校验：

| 文件（`%LocalAppData%\D-player\`） | SHA-256 | 核对 |
|---|---|---|
| `settings.json` | `6B1A3E49F78DDDFB875D98C654DA86CC0C4ADB9A3273A7106558EE72733BD7D9` | **MATCH=True** |
| `queue.json` | `6C43C47A700D3F0D69207BF66E47B25118BEFB2A55B9C66F9226A624C389F34D` | **MATCH=True** |
| `library-cache.json` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | **MATCH=True** |

---

## 5. 独立全分支终审与闭环

- 由独立 `pro` 级审查子代理（`Phase 38 Final Branch Reviewer`）对 `e181cae..df7398c` 进行了只读整分支审查。
- 识别出的 **1 个 Critical + 3 个 Important** 已在同一轮次全部修复并回归验证全绿（688/688）：
  1. **Critical**：移除 `PlayQueueDrawer.xaml` 中 `UpNextList.ItemTemplate` 误挂的串线右键菜单；
  2. **Important #1**：调整 `MainWindow` 构造器先订阅 `_vm.PropertyChanged` 再赋值 `DataContext`，关闭抽屉时兼容 `Keyboard.FocusedElement is null` 兜底归还主窗体焦点；
  3. **Important #2**：在 `PlaylistsViewModel.UnhookPlaylistVm` 与 `PlaylistViewModel.Cleanup` 中取消在途 Gapless 预装并清 `IsActivePlaylist = false`，新增 `RemoveActivePlaylist_WhileGaplessPreloadInFlight_CancelsRemovedPlaylistPreloadBeforeIsolatedUpNext` 回归测试（RED → GREEN）；
  4. **Important #3**：`PlayQueueDrawer.xaml.cs` 与 `PlaylistView.ContextMenu.cs` 离屏多选收集改为 `HashSet<object>(ReferenceEqualityComparer.Instance)` 避免 `Track` record 值相等误选重复曲目。
- 5 项 Minor 建议均按纪律暂缓并记录供后续酌情迭代（`HydrateUpNextMetadata` 异步化、`RestoreLastPlayedAsync` 加载失败回滚、超大歌单视口裁剪刷新、`OnUnloaded`/`OnLoaded` 二次挂树重连、多选原位拖放 no-op 短路）。

---

## 6. 实机手动试用回归修复（2026-12-23）

- **问题**：在音乐库专辑详情页右键曲目时应用闪退（`System.InvalidOperationException: 用于类型“MenuItem”的样式不能应用于类型“Separator”`）。
- **根因**：`Themes/Controls.xaml` 中 `DarkContextMenuStyle` 设置了 `ItemContainerStyle="{StaticResource DarkMenuItemStyle}"`。在 `DataTemplate` 内由 `ListBox` 实例化的 `<Separator Style="{StaticResource DarkMenuSeparatorStyle}"/>` 的 `Style` 属性值来源为 `ParentTemplate`（非 `Local`），打开菜单时 `ItemsControl.ApplyItemContainerStyle` 将 `TargetType="MenuItem"` 强行应用到 `Separator` 导致崩溃（涉及 `LibraryView.xaml` 内 4 处带分隔线的 `DataTemplate` 菜单）。
- **修复**：移除 `DarkContextMenuStyle` 的 `ItemContainerStyle`，改在 `DarkContextMenuStyle` 的 `<Style.Resources>` 内声明隐式 `MenuItem`、`{x:Static MenuItem.SeparatorStyleKey}` 与 `Separator` 样式（分别 `BasedOn` `DarkMenuItemStyle` / `DarkMenuSeparatorStyle`）。
- **验证**：编译后直接加载 `D-player.dll` BAML 实例化并打开 `LibraryView`（7 处）、`PlaylistView`（1 处）、`PlayQueueDrawer`（1 处）全部 9 处右键菜单，**9 / 9 PASS**（修复前 4 处稳定复现同一异常）并验证 `MenuItem` / `Separator` 深色模板与曲目解析正常；全量 `.\tools\verify-gates.ps1 -Full -Audio`（679 默认 + 9 音频 = 688/688，WinUI 0 警告）与 `Invoke-CouplingAudit.ps1` 全绿。
