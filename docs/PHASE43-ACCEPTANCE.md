# Phase 43 验收记录（智能歌单与后台播放历史追踪 · Core + WPF，2026-12-26）

- **日期**：2026-12-26
- **分支**：`feat/phase43-smart-playlists`（隔离 worktree `.worktrees/feat-phase43-smart-playlists`，基线 `master` @ `772b047`）
- **范围（Wave 1–3 / Tasks 1–6）**：
  - **规则模型、预设目录与纯函数求值器（Task 1）**：`DPlayer.Models` 新增 `SmartPlaylistPreset`、`SmartPlaylistRule(Preset, Parameter)`、`SmartPlaylistParameterOption`、`SmartPlaylistPresetDescriptor`、`SmartPlaylistPresetCatalog`（6 个内置预设、固定下拉档位、参数归一化与自动建议命名）及 `PlayHistoryModels`（`PlayHistoryEntry` / `PlayHistoryDocument`）；`Playlist` record 末尾追加向后兼容可选字段 `SmartRule = null`（与 `SourceFolder` 互斥）；新增纯函数 `DPlayer.Services.SmartPlaylists.SmartPlaylistEvaluator` 与 `CanonicalTrackComparer`（`Artist → Album → DiscNumber → TrackNumber → TrackLocator.NormalizeUpperKey(FilePath)` 稳定兜底排序），完整支持音乐库根索引曲目与外部 `.cue` 虚拟分轨（`<cuePath>|NN`）。
  - **后台播放历史持久化、90% 自然完播计数与首次入库回填（Task 2）**：`DPlayer.Services.PlayHistory` 新增 `IPlayHistoryStore` / `JsonPlayHistoryStore`（`%LocalAppData%\D-player\play-history.json`，`SchemaVersion = 1`，接入 `DPlayerJsonContext` 源生成与 `JsonFileStore.WriteAtomicAsync` 原子写）、`PlayCompletionTracker`（全局单点订阅 `IPlaybackService`，按连续小步正向轮询增量 + 曲尾尾差补偿判定 ≥90% 自然完播，兼容无缝衔接与单曲循环）、`LibraryFirstSeenRecorder`（首轮完整非空扫描前按物理音频/`.cue` 文件创建时间回填 `FirstSeenUtc`，首轮完整非空扫描完成后锁定 `BackfillCompleted = true` 并对后续新曲目记 `nowUtc`）及 `IPlayHistoryService` / `PlayHistoryService`（内存常驻快照、**2 s** 写盘防抖、退出 `CleanupAsync` 强制刷盘），并在 `AddDPlayerCore` 完成单例注册。
  - **双主题玻璃新建/编辑弹窗、矢量图标与 RadioButton 样式（Task 3）**：`Themes/Icons.xaml` 新增 `Icon.SmartPlaylist`（Lucide `sparkles`）与 `Icon.EditRule`（Lucide `sliders-horizontal`）；`Themes/Controls.xaml` 新增 `DynamicResource` 双色板 `RadioButton` 隐式样式并补齐 `ComboBox` `ContentTemplateSelector` 绑定以支持 `DisplayMemberPath`；新增纯状态模型 `NewPlaylistDialogState` 与玻璃模态窗 `Views/Dialogs/NewPlaylistDialog`（统一承载新建普通/智能歌单与编辑智能规则，支持未手改名称时的预设+参数自动命名及手改后锁定）。
  - **智能歌单协调器、方案 A 活跃播放冻结与 VM 只读保护（Task 4）**：新增 `SmartPlaylistCoordinator` 统筹五类刷新触发（曲库索引更新、历史变更 **750 ms** 防抖、新建/编辑规则或手动刷新、切换 `ViewedPlaylist`、启动 `RestoreLastPlayedAsync` 断点续播就位后的首轮求值）与**方案 A 冻结生命周期**；`PlaylistViewModel` / `PlaylistsViewModel` 补齐全部修改命令与 `AppendTracks` 的 VM 层只读拦截、基于 `library-cache.json` 的启动秒级元数据回填及三态空列表提示文案（`SmartEmptyStateText`）。
  - **WPF 侧栏、响应式工具栏、拖拽拦截与全链路集成测试（Task 5 + 体验补强）**：`PlaylistsSidebarView` 切换至 `NewPlaylistDialog`、新增三态互斥侧栏图标（音符 / 文件夹 / 星芒）与右键「编辑智能规则…」；`PlaylistView` 隐藏手动增删清空入口、右侧并列提供「刷新」与「编辑规则」并同步 `GetToolbarItems()` 响应式折叠、禁用行内 `×` 删除 / `Delete` 键 / 列表内外拖拽，叠加居中空状态提示，同时升级表头为整列可点热区 + 悬停高亮 + `▲`/`▼` 排序指示，并开放智能歌单三态表头排序（升序 → 降序 → 恢复规则默认排序，随 `SmartRule.SortColumn`/`SortDescending` 持久化与刷新保留）；`AddToPlaylistDialog` 对智能歌单置灰禁选并给出明确原因提示；`D-player.WinUI/` 严格维持 **0 diff**。

---

## 1. 六类内置智能歌单预设规格

曲库数据源仅取音乐库根目录索引快照（`LibraryViewModel.GetTracksSnapshot()`，含外部 `.cue` 虚拟分轨；仅存在于普通歌单或文件夹歌单而不在库根下的外部文件不纳入）。时间窗口统一基于 `DateTime.UtcNow` 计算；所有预设在主排序键并列时均以 `CanonicalTrackComparer`（艺术家 → 专辑 → 碟号 → 曲号 → 归一化大写路径）稳定兜底：

| 预设枚举 (`SmartPlaylistPreset`) | 显示名称 | 可调参数（固定下拉档位） | 默认参数 | 筛选条件 | 排序规则 |
|---|---|---|---|---|---|
| `WholeLibrary` | 整个媒体库 | 无（隐藏参数行） | `null` | 曲库全部曲目 | 艺术家 → 专辑 → 碟号 → 曲号 → 路径 |
| `NeverPlayed` | 从没播放过的歌 | 无（隐藏参数行） | `null` | 无历史记录或 `PlayCount <= 0` | 艺术家 → 专辑 → 碟号 → 曲号 → 路径 |
| `Played` | 有播放记录的歌 | `不限` (`null`) / `最近 7 天` / `最近 30 天` / `最近 90 天` / `最近 365 天` | `null`（不限） | `PlayCount >= 1`，且指定天数时 `LastPlayedUtc >= nowUtc - N 天` | `LastPlayedUtc` 降序 → 兜底排序 |
| `MostPlayed` | 最常播放的歌 | `前 25 首` / `前 50 首` / `前 100 首` / `前 200 首` / `前 500 首` | `100` | `PlayCount >= 1`，排序后截取前 `N` 首 | `PlayCount` 降序 → `LastPlayedUtc` 降序 → 兜底排序 |
| `RecentlyAdded` | 最近添加的歌 | `7 天内` / `14 天内` / `30 天内` / `90 天内` / `180 天内` / `365 天内` | `30` | `FirstSeenUtc >= nowUtc - N 天` | `FirstSeenUtc` 降序 → 兜底排序 |
| `NotPlayedFor` | 很久没听的歌 | `超过 30 天` / `超过 60 天` / `超过 90 天` / `超过 180 天` / `超过 365 天` | `90` | `PlayCount >= 1`，且 `LastPlayedUtc < nowUtc - N 天` | `LastPlayedUtc` 升序（最久未听在前）→ 兜底排序 |

---

## 2. 核心机制与持久化契约核对

1. **90% 自然完播计数、无缝接力与单曲循环（`PlayCompletionTracker`）**
   - 全局仅在 `PlayHistoryService` 内订阅一次 `IPlaybackService`（与普通歌单、智能歌单、文件夹歌单、音乐库隐藏队列及 UpNext 插播上下文解耦，杜绝多歌单重复计数）。
   - 仅累加 `PositionChanged` 相邻两次轮询之间 `0 < delta <= 1.5 s` 的正向连续收听增量（负向跳变与 `> 1.5 s` 大幅前跳均视为手动 Seek，不计入收听时长；启动断点续播从中间起播亦只累计续播后的收听部分），并在曲尾叠加 `0 < Duration - MaxPosition <= 500 ms` 的轮询采样尾差补偿。
   - 仅当曲目时长 `Duration > 0`、实际有效收听时长 `>= Duration * 0.90` **且**自然到达曲尾（`TrackEnded` 或 `GaplessTransitioned`）时才记一次完整播放（`PlayCount += 1`、`LastPlayedUtc = nowUtc`）；中途切歌、手动停止或播放报错均不计数。
   - 无缝切换时 `TrackChanged(newTrack)` 先于 `GaplessTransitioned(newTrack)` 到达，追踪器在 `TrackChanged` 时将上一轮会话保存至 `_previousSession`，待 `GaplessTransitioned` 到达时精准结算旧曲（含同物理整轨 `.cue` 分轨顺播接力）；单曲循环（Repeat One）每播完一轮均重置新会话并独立累加计数，不按路径去重。
2. **`FirstSeenUtc` 首轮完整扫描回填门控（`LibraryFirstSeenRecorder`）**
   - 每次曲库索引快照更新后在后台线程对尚未记录 `FirstSeenUtc` 的曲目做差集探测，绝不阻塞 UI，亦不侵入与文件夹歌单共用的 `LibraryRootScanner`。
   - 当 `BackfillCompleted == false`（首次升级或尚未完成首轮非空扫描）时，取物理音频文件（外部 `.cue` 虚拟分轨取 `.cue` 文件自身）的 `CreationTimeUtc`（校验 `>= 1980-01-01 UTC`；无效则依次回退合法 `LastWriteTimeUtc` → `nowUtc`），避免既有老曲库全部变成“今天添加”。
   - 启动阶段读缓存或空库快照**不会**提前关闭回填门控；仅当 `SmartPlaylistCoordinator` 观测到音乐库完整经历一次后台扫描周期（`IsScanning: true → false`）且该轮曲库快照非空（`tracks.Count > 0`）时，才将 `BackfillCompleted` 置为 `true`。此后新发现的曲目（含新挂载库根目录中的旧文件）一律按发现时刻 `DateTime.UtcNow` 记录；曲目从曲库移除时保留其历史条目。
3. **方案 A 活跃播放冻结与主动刷新/编辑穿透（`SmartPlaylistCoordinator`）**
   - **自动触发冻结**：当某智能歌单为当前活跃播放歌单（`CurrentPlaylistId == vm.Id`），且处于 `Playing` / `Paused`、异步读标签装链窗口（`IsLoadingTrack` / `IsLoadingUpNextTrack`）或启动断点续播无输出待命态（`_isResumeStandby`）时判定为冻结；自动刷新触发（曲库更新、播放历史 750 ms 防抖回调、切换 `ViewedPlaylist`、启动首轮重算）仅将该歌单 ID 记入 `_pendingRefreshIds`，不改动正在播放的队列。一旦播放器进入 `Stopped` 或 `CurrentPlaylistId` 切往其他队列，立即排空并应用待刷新结果。
   - **启动顺序保证**：`MainViewModel.InitializeCoreAsync` 严格先完成 `RestoreLastPlayedAsync`（将上次播放曲目就位并同步 `CurrentPlaylistId`），随后才调用 `_smartPlaylists.InitializeAfterResumeAsync`，确保断点续播曲目不会在恢复前被重算移出智能歌单。
   - **主动操作立即生效**：用户点击工具栏「刷新」或通过「编辑规则」修改规则时，即使处于冻结态也立即重算并以批量事务替换队列，保持当前曲目不断流、不重载：若当前曲仍在新结果中，`CurrentIndex` 重定位至新下标并合并保留已加载封面元数据；若当前曲已不在新结果中，置 `CurrentIndex = -1` 让当前曲自然播完后从新列表首曲接续；同时清空 Shuffle 历史并由队列变更通知触发 `PlaylistGaplessCoordinator` 重装无缝下一曲。
4. **持久化契约（`play-history.json` & `queue.json`）**
   - `%LocalAppData%\D-player\play-history.json`：`SchemaVersion = 1`，顶层字段 `SchemaVersion` / `BackfillCompleted` / `Entries`（键统一经 `TrackLocator.NormalizeUpperKey` 归一化为大写全路径或 `<大写.CUE路径>|NN`）；`DPlayerJsonContext` 注册源生成序列化与 `JsonContractParityTests` 反射一致性校验；`PlayHistoryService` 采用 **2 s** 防抖合并写盘，应用退出由 `MainViewModel.CleanupCoreAsync` 串联排空 `FlushAsync`；文件损坏或版本未知时安全回退为空历史内存态，**不覆盖磁盘原文件**直至下一次真实产生新记录落盘。
   - `%LocalAppData%\D-player\queue.json`：维持 `SchemaVersion = 3`，仅在 `Playlist` 条目上做可选字段 `SmartRule`（`Preset` 字符串枚举 + 可选 `Parameter`）与持久化 `Items` 快照的向后兼容加法；旧版无 `SmartRule` 字段的 `queue.json` 反序列化后 `SmartRule == null`，等价普通歌单。绝不向任何音频文件写入播放计数或时间戳标签。

---

## 3. 门禁、测试与发布核对

| 项 | 方法 / 命令 | 实测结果（2026-12-26） |
|---|---|---|
| 门禁 1（Core+WPF+Tests 构建） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full`（Gate 1） | **0 警告 / 0 错误**（3.80 s） |
| 门禁 2（默认测试） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **1013 通过 / 0 失败 / 0 跳过**（6 s 329 ms） |
| 真实音频回归 | `dotnet test D-player.slnf -c Debug -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（13 s 679 ms） |
| 门禁 3（WinUI 编译与零改动） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full`（Gate 3） | **0 警告 / 0 错误**（16.02 s）；`git diff --stat 772b047..HEAD -- D-player.WinUI/` = **0 文件** |
| Release 框架依赖发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --nologo -v q` | **0 警告 / 0 错误**；引导 `D-player.exe`（`89,600 B`）+ 22 个纯托管 `.dll`，**0 个第三方原生 DLL** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true --nologo -v q` | **0 警告 / 0 错误**；单文件产物 `D-player.exe` = **`30,269,308 B`**（30.27 MB，较 Phase 42 `30,177,148 B` 仅增 `+92,160 B` / `+90.0 KB`），发布目录仅含 `D-player.exe`、`appsettings.json` 与 2 份 `.pdb`（**0 个 `.dll` / 0 个第三方原生 DLL**） |
| 零新包 / 零新抑制 | `git diff 772b047..HEAD` 扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0 / 0** |

- 全量测试口径：**1022 = 1013 默认 + 9 真实音频**。较 Phase 42（`936 = 927 + 9`）净增 **+86 条默认单元测试**（新增 `SmartPlaylistEvaluatorAndCatalogTests`、`JsonPlayHistoryStoreTests`、`PlayCompletionTrackerTests`、`LibraryFirstSeenRecorderTests`、`NewPlaylistDialogStateTests`、`SmartPlaylistCoordinatorTests`、`SmartPlaylistReadOnlyAndPersistenceTests`、`SmartPlaylistEndToEndIntegrationTests`，并扩充 `JsonContractParityTests`）。

---

## 4. 耦合审计核对

脚本：`pwsh -NoProfile -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 42 基线 | Phase 43 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`** |
| `M3 layer violations` | `0 violations` | **`0 violations`** |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 ITrackMetadataReader` | `2 members` | **`2 members`** |
| `M4 ILibraryScannerService / ILibraryCache / IPlaylistService / ISettingsPersistence` | `3 / 2 / 2 / 2` | **`3 / 2 / 2 / 2`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`**（Top 5：`PlayQueueDrawer.xaml.cs` `588`、`ReplayGainScanWorkerPool.cs` `575`、`GaplessSampleProvider.cs` `565`、`PlaylistsViewModel.cs` `552`、`LibraryRefreshScheduler.cs` `549`；新增最大文件 `SmartPlaylistCoordinator.cs` `491`、`PlayHistoryService.cs` `453`） |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

---

## 5. 已知边界与明确非目标

- **基于路径的曲目身份**：播放历史与首次入库时间以 `TrackLocator.NormalizeUpperKey`（物理文件大写绝对路径，外部 `.cue` 分轨为 `<大写.CUE路径>|NN`）为唯一键；在播放器外部重命名或移动文件后，旧路径历史记录保留在 `play-history.json` 中但不自动迁移跟随新路径。
- **统计范围边界**：智能歌单求值与 `FirstSeenUtc` 记录仅覆盖「设置 → 音乐库」所配置根目录索引内的曲目（含 `.cue` 分轨）；仅被手动添加进普通歌单或存在于非库根文件夹歌单中的外部曲目不纳入智能歌单计算。
- **明确非目标**：界面上不展示单曲播放次数、最近播放时间、红心收藏或星级评分；不提供多条件布尔组合规则编辑器；不支持普通歌单与智能歌单互相转换；不导入第三方播放器历史或生成听歌统计报表；`D-player.WinUI` 壳维持冻结零改动。

---

## 6. 人工验收清单（Manual Acceptance Checklist）

- [ ] **双主题新建对话框与自动命名**：在深色（暮紫琉璃）与浅色（霜紫晴璃）主题下点击侧栏 `+` 打开 `NewPlaylistDialog`，验证 `RadioButton`、下拉框与玻璃标题栏配色协调；切换「普通歌单 / 智能歌单」及 6 类预设与固定档位参数时名称自动联动，手动编辑名称后切换参数不再覆盖自定义名称；无参数预设（「整个媒体库」「从没播放过的歌」）自动隐藏参数行。
- [ ] **6 类预设求值与空状态提示**：分别创建 6 类智能歌单，核对初始曲目筛选与排序符合 §1 表格；在未配置音乐库根目录、尚无完播记录（如「最常播放的歌」）以及无命中结果场景下，列表区分别居中展示对应中文空状态引导文案。
- [ ] **90% 完播计数与防刷校验**：连续完整听完一首未播曲目（或微调进度后收听 ≥90% 自然播完 / 无缝切入下一首），确认该曲自动从「从没播放过的歌」移出并进入「有播放记录的歌」「最常播放的歌」；验证直接拖动进度条跳过大段（实际收听 <90%）播至结尾或中途手动切歌不会增加播放计数；验证单曲循环每自然播完一轮均累加计数。
- [ ] **方案 A 活跃播放冻结与解冻刷新**：双击播放某智能歌单（或处于暂停态），在播放期间触发曲库变更或跨过完播节点，确认当前智能歌单列表不跳动、不打断播放；待按停止（或自然播完停下 / 双击切往其他歌单）后，待刷新结果自动生效。
- [ ] **冻结期主动刷新与编辑规则**：在智能歌单播放中点击工具栏「刷新」，或通过侧栏右键「编辑智能规则…」/ 工具栏「编辑规则」修改预设参数并保存，确认列表立即更新且当前曲目不断流（仍在结果中时 `▶` 高亮跟随新位置；不在新结果中时当前曲继续播完后无缝接续新列表第 1 首）。
- [ ] **只读保护、表头排序、互通与持久化恢复**：确认智能歌单工具栏隐藏「添加 / 导入文件夹 / 导入列表 / 清空」且窄窗自适应正常；点击表头任一列支持三态排序（`▲` 升序 → `▼` 降序 → 恢复规则默认，且重启与刷新后保留，切换预设时重置）；行内无删除按钮、`Delete` 键与列表内外拖拽均被拒绝；在音乐库右键「加入歌单」弹窗中智能歌单置灰不可选并显示提示文案；验证智能歌单导出 `.m3u8`、右键扫描 ReplayGain 响度、曲目右键插队（「下一首播放 / 加入队列末尾」）以及重启应用后的队列快照与断点续播恢复全部正常。
