# D-player Phase 43 设计：智能歌单（基于本地播放历史与曲库元数据）

> 日期：2026-12-26 · 状态：用户已确认冻结口径（方案 A），待最终审阅 · 范围：`D-player.Core` + WPF 主壳（`D-player.WinUI/` 严格 0 diff）

## 1. 意图与动机

用户希望在**新建歌单时可以选择“智能歌单”**，从若干预设规则中挑一个，并调整一个参数，由程序自动维护歌单内容。用户明确表示**不在意收藏和播放次数的展示**，关注点是“让歌单自己把某一类歌聚起来”：整个媒体库、从没播放过的、有播放记录的、最常播放的、最近添加的、很久没听的。

为此需要两样当前不存在的数据：**每首歌的完整播放记录**（只在后台记录，不在界面展示计数）和**每首歌加入曲库的时间**。

## 2. 目标 / 非目标 / 反目标

**目标**

- 侧栏「+」新建歌单时可选「普通歌单 / 智能歌单」；智能歌单选择 1 个预设 + 至多 1 个参数。
- 6 个预设（见 §4），内容由规则自动计算，随曲库变化、播放记录变化、时间推移自动更新。
- 智能歌单可播放、断点续播、重启恢复、导出 `.m3u8`、右键“扫描歌单响度”、曲目行右键“下一首播放 / 加入队列末尾 / 扫描响度”，以及在侧栏重命名、删除、拖动排序。
- 侧栏右键可「编辑智能规则…」修改预设参数。
- 后台记录播放历史与加入时间，存于 `%LocalAppData%\D-player\play-history.json`，绝不改写音频文件。

**非目标（本阶段不做）**

- 界面上展示播放次数、最近播放时间、收藏 / 红心 / 评分。
- 自由条件组合规则编辑器（iTunes 式“流派 = X 且 年份 > Y”）。
- 改名 / 移动文件后的播放历史跟随（身份仍为路径；CUE 为 `路径|NN`）。
- 导入其他播放器的历史、统计报表、听歌时间线。
- 普通歌单与智能歌单之间互相转换。
- 恢复“新建文件夹绑定歌单”的界面入口，或给既有文件夹歌单补只读保护（维持现状）。
- `D-player.WinUI` 任何改动。

**反目标（做到了也算失败）**

- 正在播放智能歌单时，因为规则刷新导致队列跳动、当前曲目被移走或者打断播放。
- 引入原生 DLL（例如 SQLite）或其他新的第三方依赖。
- 播放计数逻辑放进 `PlaylistViewModel`，导致 N 个歌单重复计数。
- 用户能把智能歌单编辑成和规则不一致的状态（手动增删、拖动排序、清空、表头排序）。

## 3. 约束

- `D-player.Core` 保持 `net11.0-windows` 100% WPF-free / WinRT-free；`Tests` 只引用 Core。
- `IPlaybackService` 维持 25 个成员（M4），**不新增事件**；其他既有公开接口成员数保持不变（可新增接口）。
- 耦合审计：M2 = 0、M3 = 0、M5（Core + WPF 层目录 `.cs` > 600 行）= 0、M6 = none。当前余量偏紧：`MainViewModel.cs` 517 行、`PlaylistsViewModel.cs` 467 行，新增逻辑应放进新的类，不往这两个文件里堆。
- 新 JSON 文档类型必须在 `DPlayerJsonContext` 中注册 `[JsonSerializable]`，并更新 `JsonContractParityTests`。
- `queue.json` 保持 `SchemaVersion = 3`，只做可选字段的加法（与当年 `SourceFolder`、`LibraryPlayback` 的做法一致，旧文件缺少该字段时等同于普通歌单）。
- 0 警告 / 0 错误，零 `#pragma warning disable` / `<NoWarn>`；Release 单文件发布不新增原生 DLL。

## 4. 预设规则（用户已确认）

| 预设 | 可调参数（下拉选择） | 默认 | 筛选条件 | 排序 |
|---|---|---|---|---|
| 整个媒体库 | 无 | — | 曲库全部曲目 | 艺术家 → 专辑 → 碟号 → 曲号 → 路径 |
| 从没播放过的歌 | 无 | — | 播放次数 = 0 | 同上 |
| 有播放记录的歌 | 最近 7 / 30 / 90 / 365 天内 / 不限 | 不限 | 次数 ≥ 1，且最近一次完整播放在窗口内 | 最近播放时间降序 |
| 最常播放的歌 | 前 25 / 50 / 100 / 200 / 500 首 | 100 | 次数 ≥ 1，取前 N | 次数降序 → 最近播放时间降序 |
| 最近添加的歌 | 7 / 14 / 30 / 90 / 180 / 365 天内 | 30 | 加入时间在窗口内 | 加入时间降序 |
| 很久没听的歌 | 30 / 60 / 90 / 180 / 365 天 | 90 | 次数 ≥ 1，且最近一次播放早于 N 天前 | 最近播放时间升序（最久没听的在前） |

- 每种排序在键相同时，统一按“艺术家 → 专辑 → 碟号 → 曲号 → 路径”兜底，保证结果稳定。
- **曲库范围**：只统计音乐库根目录索引（`LibraryIndexCoordinator`）中的曲目，包括 CUE 虚拟分轨。只存在于普通歌单或文件夹歌单、不在库根下的曲目不纳入。
- 规则中的“天”按当前时间 `DateTime.UtcNow` 计算，因此**同一条规则的结果会随时间变化**（见 §7 刷新时机）。
- 参数用固定档位的下拉框，不用数字输入框（项目里没有数字输入控件，而且固定档位已经覆盖需求）。**这是我的决定。**

## 5. 播放计数口径（用户已确认：只有完整播放才计）

一次“完整播放”必须**同时满足**：

1. 曲目**自然播到结尾**：`IPlaybackService.TrackEnded`，或者以该曲为旧曲的 `GaplessTransitioned`（包括 CUE 同整轨连续接力）。中途切歌、停止、出错都不算。
2. 这一轮**实际收听时长 ≥ 曲目时长的 90%**。用户拖进度条跳过一大段，即使最后播到了结尾也不算；稍微拖一下微调位置不影响。启动时断点续播从中间开始，也只计算续播之后的部分。

**实际收听时长的计算**：一个 Core 服务（`PlayCompletionTracker`）订阅 `PositionChanged`。播放中轮询大约每 33 ms 推送一次位置，只累加相邻两次之间“小幅正向”的增量（≤ 1.5 s，用来容忍 UI 卡顿或输出切换造成的推送间隔）。负向跳变和大幅正向跳变都视为 seek，不累加。每次 `TrackChanged` 或无缝切换时清零，重新开始计算。

**计数时机与对象**：

- `TrackEnded`：计入 `_player.CurrentTrack`。
- `GaplessTransitioned(newTrack)`：计入**上一次 `TrackChanged` 记下的旧曲**（事件参数里带的是新曲）。
- 单曲循环时每一轮都计一次，**不按路径去重**（无缝预装同一首也会带回同一路径）。
- 时长取 `IPlaybackService.Duration`（加载完成后的真实值）。`Track.Duration` 构造时可能是 0，不能依赖。时长 ≤ 0 时不计。
- 每计一次：`PlayCount += 1`，`LastPlayedUtc = now`。

`PlayCompletionTracker` **只订阅 `IPlaybackService` 一次**，与播放上下文无关（普通歌单、文件夹歌单、库播放、UpNext 独立播放、无缝衔接、CUE 接力都在内），不放在 `PlaylistViewModel` 里。

## 6. 加入时间（`FirstSeenUtc`）

- 曲库索引每次更新（初始缓存加载、扫描、监听刷新）后，对每个**在 `play-history.json` 中还没有 `FirstSeenUtc` 的库内曲目**补记加入时间：
  - **首次回填**（`play-history.json` 不存在，或文档中 `BackfillCompleted = false`）：用文件的 `CreationTimeUtc`。CUE 虚拟轨用 `.cue` 文件的创建时间，读取失败时退回 `LastWriteTimeUtc`，再失败用 now。这样已有曲库不会全部变成“今天添加”。
  - **回填何时结束（我的决定，依据 builder check）**：启动时第一次索引更新来自缓存，可能为空或不完整（缓存缺失或损坏、库根尚未扫描、尚未配置库根）。因此 `BackfillCompleted` **不会**在第一次收到更新时置 true，而是要等到升级后**第一轮完整扫描结束**（曲库 `IsScanning` 从 true 变为 false，且这一轮的结果非空）时才置 true。在此之前见到的所有曲目，一律按创建时间回填。如果升级时没有配置任何库根，回填会一直挂起，直到第一次扫描出非空结果为止，此时第一次加入的库根被视为“已有曲库”。
  - **之后新发现的曲目**：用发现时刻的 `DateTime.UtcNow`（更接近“加入曲库”的含义；新加一个库根时，里面的老文件也算刚加入）。
- 补记在后台线程完成，不阻塞 UI。曲目从曲库中消失时**保留**它的历史记录（文件回来后历史还在），本阶段不做清理。
- 这个流程不改动 `LibraryRootScanner`（它同时服务于文件夹歌单），而是在拿到曲库索引快照后做集合差。**这是我的决定。**

## 7. 智能歌单的行为

### 7.1 数据模型

- `Playlist` record 末尾追加可选参数 `SmartPlaylistRule? SmartRule = null`。非 null 表示智能歌单（与 `SourceFolder` 互斥）。`SmartPlaylistRule(SmartPlaylistPreset Preset, int? Parameter)`，枚举值 `WholeLibrary / NeverPlayed / Played / MostPlayed / RecentlyAdded / NotPlayedFor`。`Played` 的参数为 null 表示“不限”。
- `Items` 照常持久化计算结果的路径列表，所以重启后可以立即恢复、断点续播，不必等曲库加载完。
- `PlaylistViewModel` 暴露 `SmartRule` / `IsSmartPlaylist`（可变，支持编辑规则），`ToRecord()` 带上这两个字段。

### 7.2 刷新时机

规则求值是纯函数：`SmartPlaylistEvaluator.Evaluate(rule, 曲库快照, 历史快照, nowUtc) → 有序路径列表`。以下情况触发对智能歌单的重算：

1. 曲库索引更新完成（由 `MainViewModel` 居中转发：`LibraryViewModel` 依赖 `PlaylistsViewModel`，不能反向依赖）。
2. 新记了一次完整播放（防抖约 1 s，合并连续事件）。
3. 新建智能歌单，或者编辑了它的规则。
4. 用户切换到查看该智能歌单（`ViewedPlaylist` 变化），用来覆盖随时间推移导致的结果变化。
5. 启动时，曲库索引第一次就绪之后。

**冻结口径（用户选定方案 A：自动触发冻结，主动操作立即生效）**

- **冻结条件**：该智能歌单是当前播放歌单（`CurrentPlaylistId` 指向它），**并且**播放器状态为 Playing 或 Paused（包括重启后断点续播恢复出来的暂停状态，以及以它为锚点插播 UpNext 曲目的期间）。
- **不冻结**：播放器为 Stopped，或者没有装载曲目。例如 Repeat Off 时一轮播完自然停下、播放出错停下，或者当前播放歌单已经是别的歌单或库播放。
- **自动触发**（§7.2 的 1、2、4、5）在冻结期间**只标记“待刷新”，不改动队列**。冻结解除时（状态变为 Stopped，或者 `CurrentPlaylistId` 切走）立即执行待刷新。用户在冻结期间查看这个歌单，看到的就是正在播放的队列。
- **主动操作**（触发 3“编辑规则”、工具栏「刷新」按钮）**即使在冻结中也立即刷新**，采用“保留当前曲”的语义：
  - 当前曲目继续播放或保持暂停，不打断、不重新加载。
  - 如果当前曲在新列表中，`CurrentIndex` 指向它在新列表中的位置，之后按新列表继续往下播。
  - 如果当前曲不在新列表中，它照常播完，之后从新列表的第一首开始。（例如把 `CurrentIndex` 设为“列表开头之前”，具体做法由实现者参照现有 `ApplySnapshot` 修正 `CurrentIndex` 的方式决定。）
  - 需要同时清空 Shuffle 历史，并刷新无缝预装的下一首（`RefreshGaplessNextTrack`），避免播完后接上旧列表里的歌。
- **非冻结时应用结果**：整体替换队列（`ReplaceQueue`，在 `BeginQueueBatch / EndQueueBatch` 内执行）。`CurrentIndex` 重置为普通歌单“未播放”状态的约定值。
- **启动顺序（我的决定，依据 builder check）**：触发 5（曲库第一次就绪后的重算）必须排在 `MainViewModel.InitializeCoreAsync` 的 `RestoreLastPlayedAsync` **之后**执行。否则上次那首歌可能因为重算被移出智能歌单，导致断点续播失败或落到别的歌单。续播恢复进智能歌单后，它处于暂停态，按上面的冻结口径冻结。
- **启动加载元数据（我的决定）**：智能歌单在 `Hydrate` 时用曲库缓存（`library-cache.json`）回填元数据，不走 `LoadMetadataForNormalPlaylistSync` 那条在 UI 线程上逐个读标签的路径。

### 7.3 只读保护（必须完整补齐）

对 `IsSmartPlaylist = true` 的歌单：

| 操作 | 处理 |
|---|---|
| 工具栏「添加」「导入文件夹」「导入列表」「清空」 | 隐藏，并同步更新 `PlaylistView.xaml.cs` 的 `GetToolbarItems()` 响应式布局 |
| 工具栏「导出」 | 保留 |
| 工具栏右侧 | 显示「刷新」（立即刷新，保留当前曲，见 §7.2）和「编辑规则」两个入口，与文件夹歌单的刷新按钮在同一列；「编辑规则」打开编辑对话框 |
| 行内 × 按钮、Delete 键删除 | 禁用或隐藏 |
| 列表内拖动重排、外部文件拖入 | 拒绝（不显示插入线） |
| 表头点击排序 | 禁用（顺序由规则决定） |
| `AddTracksCommand` / `ImportFolderToCurrentCommand` / `DropExternalFiles` / `MoveTracks` / `RemoveTrack` / `ClearQueue` / `SortBy` / `ImportPlaylistFileAsync` | VM 层同样拦截（直接返回，或 CanExecute 为 false），防止绕过 UI |
| 曲库“加入歌单”对话框（`AddToPlaylistDialog`） | 与文件夹歌单相同：置灰、不可选，提示“智能歌单由规则自动生成，不能手动加入”；`PlaylistsViewModel.AppendTracks` 同样拒绝 |
| 重命名、删除、侧栏拖动排序、播放、Shuffle / Repeat、断点续播、导出、扫描响度、曲目右键 下一首播放 / 加入队列末尾 | 照常可用 |

### 7.4 界面

- **新建对话框**（替代 `AddBtn_Click` 里的 `PromptDialog`），新建一个 `NewPlaylistDialog`，样式沿用 `AddToPlaylistDialog` / `PromptDialog` 的玻璃对话框（`TitleBar`、`DialogPrimaryButton` / `DialogSecondaryButton`、`ThemeManager.RegisterWindow(isDialog: true)`），亮色和深色主题都要验证：
  ```
  新建歌单
  名称： [ 最常播放的歌 · 前 100 首 ]
  类型： (•) 普通歌单   ( ) 智能歌单
  规则： [ 最常播放的歌        ▾ ]   ┐ 选择“智能歌单”时才显示
  范围： [ 前 100 首           ▾ ]   ┘ 无参数的预设隐藏这一行
                         [取消] [创建]
  ```
  - 选择“智能歌单”后，如果用户还没手动改过名称，名称会随预设和参数自动生成（如“最常播放的歌 · 前 100 首”）。用户一旦手动编辑过名称，就不再自动覆盖。**这是我的决定。**
  - 项目没有全局 RadioButton 样式，需要新增一个与主题一致的 RadioButton 隐式或命名样式（两套主题都要适配）。
- **编辑规则**：侧栏歌单右键菜单增加「编辑智能规则…」（只对智能歌单显示）；工具栏的「编辑规则」入口打开同一个对话框的编辑模式（类型固定为智能歌单，不可切换；名称可以一并修改）。
- **侧栏图标**：智能歌单使用新的图标（如 Lucide `sparkles` 或 `wand` 几何，加入 `Themes/Icons.xaml`），与普通歌单的音符图标、文件夹歌单的文件夹图标通过 DataTrigger 互斥显示。
- **空状态**：智能歌单当前没有曲目时，列表区域显示一行提示（我的决定），例如：
  - 未配置音乐库根目录：“先在设置中添加音乐库目录”
  - 最常播放、有播放记录、很久没听：“完整听完歌曲后，这里会自动出现”
  - 其他：“暂时没有符合条件的歌曲”

## 8. 播放历史存储

- 文件：`%LocalAppData%\D-player\play-history.json`，`SchemaVersion = 1`。
  ```json
  {
    "SchemaVersion": 1,
    "BackfillCompleted": true,
    "Entries": {
      "D:\\MUSIC\\ALBUM\\01.FLAC": { "PlayCount": 3, "LastPlayedUtc": "2026-12-26T12:00:00Z", "FirstSeenUtc": "2025-03-01T08:00:00Z" },
      "D:\\MUSIC\\LIVE.CUE|03":   { "PlayCount": 0, "LastPlayedUtc": null, "FirstSeenUtc": "2026-12-20T10:00:00Z" }
    }
  }
  ```
- 键使用 `TrackLocator.NormalizeUpperKey`（与 ReplayGain 缓存一致，大小写不敏感，CUE 带 `|NN`）。
- 新增接口 `IPlayHistoryStore` 与实现 `JsonPlayHistoryStore`，模仿 `JsonReplayGainCache` 的写法：`SemaphoreSlim`，读失败返回空文档，用 `JsonFileStore.WriteAtomicAsync` 原子写。内存中常驻一份字典，**写盘防抖约 2 s**，应用关闭时在 `MainViewModel.CleanupCoreAsync` 的流程中 flush。
- 在 `ServiceCollectionExtensions.AddDPlayerCore` 中注册，并在 `DPlayerJsonContext` 中注册文档类型。
- 文件损坏或版本不认识时，按空历史处理，**不覆盖原文件**，直到下一次正常写入。（备份或重命名损坏文件留给实现者决定。）

## 9. 组件清单（Core 优先，均为新文件，避免撑大现有文件）

| 组件 | 位置（建议） | 职责 |
|---|---|---|
| `SmartPlaylistRule` / `SmartPlaylistPreset` | `D-player.Core/Models/` | 规则模型，纯数据 |
| `SmartPlaylistPresetCatalog` | `D-player.Core/Models/` 或 `Services/SmartPlaylists/` | 预设的显示名、参数档位、默认值、自动名称格式 |
| `SmartPlaylistEvaluator` | `D-player.Core/Services/SmartPlaylists/` | 纯函数求值与排序 |
| `IPlayHistoryStore` / `JsonPlayHistoryStore` / `PlayHistoryDocument` | `D-player.Core/Services/PlayHistory/` | 历史持久化 |
| `PlayCompletionTracker` | `D-player.Core/Services/PlayHistory/` | 订阅播放事件，判定完整播放并写入历史 |
| `LibraryFirstSeenRecorder` | `D-player.Core/Services/PlayHistory/` | 曲库快照差集，补记加入时间（含首次回填） |
| `SmartPlaylistCoordinator` | `D-player.Core/ViewModels/` | 管理刷新触发、防抖、正在播放冻结与待刷新、调用求值并替换队列 |
| `NewPlaylistDialog` | `Views/Dialogs/` | 新建与编辑规则对话框 |
| 只读保护 | `PlaylistViewModel`、`PlaylistView*`、`PlaylistsSidebarView*`、`AddToPlaylistDialog*` | 见 §7.3 |

`LibraryViewModel` 需要对外提供曲库曲目快照（目前 `CreateTracksSnapshot()` 只在内部使用）和“索引已更新”的通知。由 `MainViewModel` 居中把通知转给 `SmartPlaylistCoordinator`。具体形式（事件、回调或共享的只读服务）由实现者在不违反 M3、不超过 M5 的前提下决定。

## 10. 方案比较（已选定）

| 方案 | 说明 | 取舍 | 结论 |
|---|---|---|---|
| **一：沿用文件夹歌单模式** | 智能歌单是带规则字段的 `Playlist`，内容算好后写进 `Items`；复用播放、续播、导出、右键等整套机制 | 改动集中，符合“新建歌单时选类型”；需要补齐只读保护（文件夹歌单本身没有） | **用户选定** |
| 二：独立的一类 | 侧栏单独分组和独立页面 | 播放、续播、右键菜单都要重做，工作量约翻倍，新建入口与用户设想不一致 | 放弃 |
| 存储用 SQLite | 用数据库存播放历史 | 引入原生 DLL，违反“零第三方原生 DLL”；以当前曲库规模 JSON 足够 | 排除 |

## 11. 测试与验收要点

- **求值器**：6 个预设 × 参数边界（窗口边界当天、前 N 截断、并列次数、空历史、空曲库、CUE 虚拟轨），以及排序兜底的稳定性。
- **计数器实现提示**：无缝切换时，`TrackChanged(新曲)` 和 `DurationChanged` 会先于 `GaplessTransitioned` 到达，所以计数器必须自己缓存“旧曲 + 旧时长 + 已收听时长”。
- **计数器**（用 Fake `IPlaybackService` 驱动事件序列）：自然结束计数；中途切歌不计；拖动跳过大段后播到结尾不计；小幅 seek 仍计；无缝衔接时计旧曲而不是新曲；单曲循环每轮计数；断点续播从中间开始不计；`Duration = 0` 不计；同一曲目不会因为多个歌单而重复计数。
- **加入时间**：首次回填用创建时间，之后新发现的曲目用 now；曲目消失后历史保留；CUE 轨用 `.cue` 文件的时间。
- **存储**：往返序列化、损坏文件按空历史处理且不覆盖、防抖写入、关闭时 flush、`JsonContractParityTests`。
- **冻结**：智能歌单正在播放或暂停时，曲库更新和播放计数都不改动队列；状态变为 Stopped 或者切换到其他歌单后执行待刷新；冻结中编辑规则或点「刷新」立即生效，当前曲不中断（分别覆盖当前曲在新列表中和不在新列表中两种情况，并且无缝预装的下一首要更新）；启动时重算排在断点续播之后，续播能正确恢复到智能歌单。
- **回填**：第一次索引更新为空或不完整时不结束回填；第一轮完整扫描结束且结果非空后才置 `BackfillCompleted`。
- **持久化**：`queue.json` 带 `SmartRule` 往返；旧文件没有该字段时等同于普通歌单。
- **只读保护**：§7.3 每个 VM 入口都有测试。
- **门禁**：`tools/verify-gates.ps1 -Full`（Debug 0W/0E、默认测试全绿、WinUI 门禁 3 编译）、AudioDevice 测试、耦合审计（M2 = 0、M3 = 0、M4 不回退、M5 = 0、M6 = none）、`D-player.WinUI/` 0 diff、Release 单文件发布。
- **人工验收**：新建 6 种智能歌单，亮色和深色主题下的对话框外观，完整听完一首后“最常播放 / 有播放记录 / 从没播放过”的变化，正在播放时队列不跳动，编辑规则，导出 `.m3u8`。

## 12. 留给实现者的决定

- `CurrentIndex` 在替换队列后的取值约定（与普通歌单“未播放”状态保持一致）。
- 曲库快照和更新通知的具体暴露形式（遵守 M3 / M5）。
- 刷新防抖的具体时长（建议 0.5–1 s）、历史写盘防抖的具体时长（建议约 2 s）。
- 损坏的 `play-history.json` 是否改名备份。
- 新图标的具体几何形状和 RadioButton 样式的细节（两套主题都要协调）。
- 新建对话框的尺寸和布局细节。
