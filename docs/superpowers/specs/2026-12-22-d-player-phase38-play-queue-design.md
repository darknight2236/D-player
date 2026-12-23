# Phase 38 设计文档：正在播放队列抽屉与临时插队（Core + WPF）

- **状态**：待审阅（2026-12-22）
- **日期**：2026-12-22
- **范围**：`D-player.Core`（`QueueState` 加法持久化字段、`PlaylistsViewModel.UpNext.cs`、`PlaylistViewModel.Gapless.cs` 无缝联动、`MainViewModel` 队列门面与抽屉状态、`LibraryViewModel` 插队转发、`WindowShortcutAction`）+ WPF 主壳（`Views/Controls/PlayQueueDrawer.xaml(.cs)`、`Views/MainWindow.xaml(.cs)`、`Views/Controls/PlayerBar.xaml(.cs)` + `PlayerBar.Layout.cs`、`Views/Controls/PlaylistView.xaml` + `PlaylistView.ContextMenu.cs`、`Views/Controls/LibraryView.xaml` + `LibraryView.QueueMenu.cs`、`Themes/Icons.xaml`、`Themes/Controls.xaml`）
- **基线**：`master`（`e181cae`），测试基线 **650 默认 + 9 真实音频 = 659**

---

## 1. 意图与背景

阶段 31～37 已补齐三态音频输出（WASAPI 共享/独占 + ASIO）、无缝播放、系统媒体控制（SMTC）、全局快捷键、深色托盘与纯本地歌词显示。但在日常使用中，用户仍无法随时直观查看「当前到底在播哪份列表、排在什么顺序、接下来会播哪几首」，尤其在音乐库播放某张专辑或切去浏览其他歌单时，缺乏随时查看、双击跳转与临时插队的统一视图。

本阶段引入**「正在播放队列」抽屉**与**「临时插队（Up Next）」**机制：
- 入口按钮紧邻底部 `PlayerBar` 的播放控制按钮组（`[循环]` 右侧），点击（或 `Ctrl+L`）从窗口右侧滑出/展开深色覆盖抽屉，不遮挡标题栏与播放栏；
- 采用用户选定的**方案一（独立插队区 Up Next + 当前播放列表）**，既提供完整的插队、拖拽重排、移除与双击跳转能力，又完全保留现有的双指针歌单模型、侧栏 `▶` 标记、实时歌单同步，并绝不悄悄改坏用户已保存的歌单或文件夹绑定歌单。

---

## 2. 目标、非目标与硬约束

### 2.1 目标
- **清晰的双区块队列视图**：
  - 顶部「正在播放」卡片展示当前出声曲目（插队曲带轻量「插队」徽标）；
  - 中部「接下来播放（Up Next）」展示用户临时插队的待播曲目，支持双击播放、拖拽重排（含多选 + 紫色插入线）、行末 `×` 直接移除、一键清空插队；
  - 底部「当前播放列表」以**正常顺序**完整展示当前活跃播放上下文（来源名称 + 曲目总数），打开抽屉时自动滚到当前曲位置，支持双击任意曲目跳转播放与右键插队；当来源为临时音乐库会话（`LibraryPlayback`）时还支持拖拽重排、行末 `×` 移除与清空，当来源为已保存歌单或文件夹绑定歌单时保持只读跳转。
- **全场景右键临时插队**：
  - 音乐库（专辑瓷砖、专辑详情头部、专辑曲目行、搜索结果专辑/单曲）与歌单页（单选或多选行）、以及队列抽屉底部列表均支持右键「下一首播放」与「加入队列末尾」；
  - 插队操作绝不修改原歌单内容。
- **播放推进与 Gapless（无缝播放）完全贯通**：
  - 除单曲循环自然播完重播当前曲外，`UpNext` 永远拥有最高播放优先级（即使处于随机播放模式，也不打乱插队顺序）；
  - `UpNext` 增删、重排、清空即时刷新 `IPlaybackService.SetNextTrackAsync`，保证「原歌单 ↔ 插队曲 ↔ 下一首插队曲 ↔ 回落原歌单」全程真·零静音无缝衔接；
  - 播放插队曲时保留原播放列表锚点 `CurrentIndex`，插队播完后无缝接回原列表下一首；播放插队曲期间原歌单行不误亮 `▶`，点「上一首」优先回到原列表锚点曲。
- **重启持久化与断点续播无报错**：
  - `queue.json` 以向后兼容加法字段持久化待播插队路径（`UpNextItems`）及退出时正在播的插队曲路径（`ActiveUpNextPath`），重启后自动回填元数据，断点续播停在插队曲时也能无缝就位不弹窗。
- **窄窗零碰撞与快捷操作**：
  - `PlayerBar` 新增第 6 枚队列按钮（含激活高亮与插队计数小徽标），调整三档响应式阈值确保 `MinWidth = 600px` 下零重叠；
  - 新增快捷键 `Ctrl+L` 切换队列抽屉、抽屉打开时按 `Esc` 收起（同步写入 `WindowShortcutCatalog`），抽屉内操作按钮全部 `Focusable="False"`，关闭时清理内部焦点避免焦点陷阱。

### 2.2 非目标
- **不做随机播放（Shuffle）的真实预洗牌顺序队列**：按用户明确要求，保持随机播放现有运行时抽签机制不变，队列抽屉始终按正常顺序展示当前播放列表（插队区永远按插队顺序优先播放）。
- **不做重做整体播放架构为快照队列**：保留 `PlaylistsViewModel` 双指针（`ViewedPlaylist` vs `CurrentPlaylist`）与 `_libraryPlayback` 模型。
- **不在队列抽屉中直接修改已保存歌单或文件夹绑定歌单**：编辑歌单继续由主区域 `PlaylistView` 承担。
- **不做播放历史记录页（Recently Played）**、跨列表拖拽（从主区域直接拖进抽屉）、或「保存队列为新歌单」。
- **不扩张 `IPlaybackService`**（`M4` 维持 `25` 成员）与不改动冻结的 `D-player.WinUI/`。

### 2.3 硬约束
- 零新增 NuGet 包。
- `D-player.Core` 与 `Tests` 保持 `net11.0-windows`（100% WPF-free）。
- 冻结的 `D-player.WinUI/` 保持 **0 行 diff**，并继续通过 `tools/verify-gates.ps1 -Full`（Gate 3 编译 0 warnings / 0 errors）。
- 现有 `PlaylistsViewModel`、`PlaylistViewModel`、`MainViewModel` 构造函数签名保持向后兼容（零破坏性变更）。
- 耦合审计不变量：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC` 文件、`M6 = none`；并且不让已逼近上限的老文件（`PlayerBar.xaml.cs` 590 LOC、`PlaylistView.xaml.cs` 569 LOC、`LibraryView.xaml.cs` 523 LOC）突破 600 LOC，统一用 partial 文件 / 新控件拆分。
- 全仓手写源码零 `#pragma warning disable` / `NoWarn`。

---

## 3. 备选方案与选型

1. **方案一（用户选定）：独立插队区（Up Next）+ 当前播放列表（Spotify / Apple Music 模式）**
   - 保留现有双指针歌单与 `_libraryPlayback` 架构，新增跨上下文的独立「接下来播放（Up Next）」待播队列与「正在播放插队曲（`ActiveUpNextTrack`）」状态。
   - **优点**：绝不误改用户已保存歌单；所有现有侧栏 `▶`、实时歌单编辑联动、650 条既有测试与冻结 WinUI 契约零破坏；支持全场景临时插队与无缝衔接。
   - **权衡**：抽屉采用「正在播放 + 接下来播放 + 当前播放列表」分节展示，已保存歌单在抽屉底部只读跳转（编辑留在歌单页）。
2. **方案二：全局独立运行时快照队列（网易云 / foobar2000 模式）**
   - 每次从歌单或音乐库播歌时将整个列表复制到唯一运行时队列，抽屉仅展示单列表且处处可拖拽/移除/清空。
   - **未采用原因**：需重写现有双指针与侧栏 `▶` 契约并迁移大量既有测试，且与歌单页实时编辑解耦后容易让用户疑惑「刚往歌单里加的歌为何队列里没同步」。
3. **方案三：混合写时复制（Copy-on-Edit）**
   - 平时直接映射当前歌单，一旦在抽屉里编辑才暗中分叉为独立快照。
   - **未采用原因**：用户编辑时播放归属与侧栏 `▶` 标记会突然跳变，心智不够透明。

---

## 4. Core 数据模型、状态机与持久化（`D-player.Core`）

### 4.1 持久化快照 `QueueState`（`D-player.Core/Models/QueueState.cs`）

`SchemaVersion` 保持 `3`，与 Phase 24 的 `LibraryPlayback` 采用相同的**向后兼容加法字段**策略（旧版 `queue.json` 缺失时反序列化为 `null`，无需版本号迁移，`DPlayerJsonContext` 自动生成序列化元数据）：

```csharp
/// <summary>Phase 38: 待播插队列表（文件路径顺序）；旧文件缺失反序列化为 null。</summary>
public IReadOnlyList<string>? UpNextItems { get; init; }

/// <summary>Phase 38: 关闭时若正在播放插队曲，记录其文件路径以支持无缝断点续播；否则为 null。</summary>
public string? ActiveUpNextPath { get; init; }
```

- **`BuildSnapshot()`**：
  - `UpNextItems = UpNextTracks.Count > 0 ? UpNextTracks.Select(t => t.FilePath).ToArray() : null`
  - `ActiveUpNextPath = ActiveUpNextTrack?.FilePath`
- **`Hydrate(QueueState snapshot)`**：
  - 清空旧 `UpNextTracks` 与 `ActiveUpNextTrack`；
  - 若 `snapshot.UpNextItems` 非空，按顺序过滤 `File.Exists(path)`，调用 `_metadataReader.CreateFallback(path)` 填充 `UpNextTracks`；
  - 暂存待恢复的 `snapshot.ActiveUpNextPath`（若非空且 `File.Exists`），供启动阶段回填元数据与断点续播识别。
- **元数据回填（`MainViewModel.InitializeCoreAsync`）**：
  - 在 `Library.InitializeAsync()` 完成后，调用 `Playlists.HydrateUpNextMetadata(Library.CachedEntriesByPath)`：优先从音乐库缓存命中补全 `Title/Artist/Album/Duration/TrackNumber/DiscNumber`，缓存未命中项（例如来自音乐库外的普通歌单曲目）再同步调用 `_metadataReader.ReadAsync(path).GetAwaiter().GetResult()` 兜底（单条失败静默保留占位 `Track`）。
- **断点续播（`MainViewModel.RestoreLastPlayedAsync`）**：
  - 查找顺序更新为：**① 已持久化的 `ActiveUpNextPath`（精确忽略大小写匹配 `settings.LastPlayedPath` 且文件存在） → ② `Playlists.FindPlaylistTrackByPath(path)`**。
  - 若命中 ①：读取完整元数据（含封面），设为 `Playlists.RestoreActiveUpNextTrack(track)`，加载到 `_player.LoadAsync(track, attachOutput: false)` 并 Seek 到上次位置，同时**保留原有 `CurrentPlaylistId`（含孤立插队态的空串 `""`）与原歌单锚点 `CurrentIndex`**！用户按 `▶` 后无缝继续播放该插队曲，播完后自然推进后续 `UpNext` 或回落原歌单下一首。
  - 若 `settings.LastPlayedPath` 未命中 `ActiveUpNextPath`（例如恢复了正常歌单曲目或无记录），清除暂存的 `ActiveUpNextPath` 避免状态错位。
- **孤立插队态重启保留（`JsonPlaylistService.LoadAsync` + `PlaylistsViewModel.Hydrate`）**：
  - 当 `loaded.CurrentPlaylistId == ""` 且存在有效 `loaded.ActiveUpNextPath` 时，`JsonPlaylistService.LoadAsync` 与 `PlaylistsViewModel.Hydrate` **原样保留 `CurrentPlaylistId == ""`**（不强行改写成 `Playlists[0].Id`，`ViewedPlaylist` 仍正常落到 `Playlists.FirstOrDefault()`），防止孤立插队重启后侧栏误亮无关歌单 `▶` 或播完续播无关歌单；
  - `JsonPlaylistService.LoadAsync` 在 `loaded.Playlists.Count == 0` 时，若 `LibraryPlayback`、`ActiveUpNextPath` 或非空 `UpNextItems` 任一存在，均保留 `loaded` 不回退 `Seed()`。

### 4.2 统一播放代际令牌与 UpNext 状态机（`D-player.Core/ViewModels/PlaylistsViewModel.UpNext.cs`）

为严格遵守 `M5 <= 600 LOC`，全部 UpNext 状态、命令、无歌单兜底推进逻辑均放在新建 partial 文件 **`D-player.Core/ViewModels/PlaylistsViewModel.UpNext.cs`**（预计 ~280 LOC），对现有 `PlaylistsViewModel.cs` 仅做极小接入（构造函数挂接与清理调用、`BuildSnapshot` / `Hydrate`、`RemovePlaylist` 联动）。

#### 公开属性与派生属性（`PlaylistsViewModel`）
```csharp
/// <summary>待播插队队列（优先于当前播放列表的下一首，按插入顺序播放）。</summary>
public ObservableCollection<Track> UpNextTracks { get; } = new();

/// <summary>当前正在播放的临时插队曲；null 表示当前并非播放插队曲。</summary>
[ObservableProperty]
[NotifyPropertyChangedFor(nameof(IsPlayingUpNext))]
private Track? _activeUpNextTrack;

public bool IsPlayingUpNext => ActiveUpNextTrack is not null;
public bool HasUpNextTracks => UpNextTracks.Count > 0;
public int UpNextCount => UpNextTracks.Count;

/// <summary>队列按钮角标文本：0 为空串，1~99 显示数字，>=100 显示 "99+"。</summary>
public string UpNextBadgeText => UpNextTracks.Count switch
{
    <= 0 => string.Empty,
    <= 99 => UpNextTracks.Count.ToString(),
    _ => "99+",
};

/// <summary>当前活跃播放列表是否可在队列抽屉中直接编辑（仅临时音乐库队列允许，保护已保存歌单）。</summary>
public bool IsCurrentPlaylistEditableInDrawer =>
    CurrentPlaylist is not null && ReferenceEquals(CurrentPlaylist, _libraryPlayback);

/// <summary>当前活跃播放列表的展示来源标题（例如 "POP" / "默认歌单" / 空串）。</summary>
public string CurrentPlaylistDisplayName => CurrentPlaylist?.Name ?? string.Empty;
```

> **设计决定（默认提案）**：当 `UpNextTracks` 变化时，自动触发 `OnPropertyChanged(nameof(HasUpNextTracks))`、`OnPropertyChanged(nameof(UpNextCount))`、`OnPropertyChanged(nameof(UpNextBadgeText))`、`StateChanged`、通知 `CurrentPlaylist?.NotifyUpNextStateChanged()` 及 `NextTrackCommand.NotifyCanExecuteChanged()`，并触发 `RefreshActiveGaplessNextTrack()`。当 `CurrentPlaylistId` 或 `Playlists` 变化时，同步触发 `IsCurrentPlaylistEditableInDrawer` 与 `CurrentPlaylistDisplayName` 的 `PropertyChanged`。

#### 双令牌并发仲裁（同时隔离跨歌单编辑与竞态切歌）
- **本地队列令牌（`PlaylistViewModel._playToken`，每歌单私有）**：继续只由本歌单的 `PlayTrackAtAsync`、`RemoveTrack`、`MoveTracks`、`UnloadCurrentTrack` 递增，防止本歌单在 `ReadAsync` 期间增删/重排导致 `Queue[index] = meta` 写错位，**绝不误杀其他歌单或正在加载中的插队曲**。
- **全局播放代际令牌（`PlaylistsViewModel._playbackEpoch`）**：
  - `internal int AcquirePlaybackEpoch() => Interlocked.Increment(ref _playbackEpoch);`
  - `internal int CurrentPlaybackEpoch => Volatile.Read(ref _playbackEpoch);`
  - **仅在真正争夺或撤销全局音频播放权时递增**：① `PlaylistViewModel.PlayTrackAtAsync` 入口；② `PlaylistsViewModel.PlayUpNextTrackCoreAsync` 入口；③ `PlaylistViewModel.UnloadCurrentTrack` **当且仅当** `IsActivePlaylist && !(Container?.IsPlayingUpNext ?? false)` 时；④ `PlaylistsViewModel.RemovePlaylist` 卸载当前活跃歌单时。
- **双校验规则**：
  - `PlaylistViewModel.PlayTrackAtAsync` 同时捕获 `(myLocalToken, myGlobalEpoch)`，每次 `await` 醒来校验 `myLocalToken == _playToken && IsGlobalEpochCurrent(myGlobalEpoch)`；
  - `PlaylistsViewModel.PlayUpNextTrackCoreAsync` 捕获并校验 `myGlobalEpoch == CurrentPlaybackEpoch`（且在 `await _metadataReader.ReadAsync` 之前先调用 `CurrentPlaylist?.CancelGaplessForExternalPlay(clearPlayer: true)` 推进旧歌单 `_gaplessSessionToken` 并撤回预装槽）。
- **效果**：① 用户在非播放歌单 B 删/拖曲目，或在播插队曲 X 期间删/清空原歌单 A，均不打断在途加载的 X；② 任意快速的歌单双击 / 插队双击 / 连切仍被全局 epoch 严格序列化，杜绝旧 `LoadAsync` 晚到覆写。

#### UpNext 核心操作与精确语义
| 方法 / 命令 | 行为 | 是否触发播放 | 是否修改原歌单 |
|---|---|---|---|
| `EnqueueNext(IReadOnlyList<Track> tracks)` | 忽略空集合；将 `tracks` 按原顺序插入 `UpNextTracks` 头部（索引 `0..n-1`），刷新 Gapless | 否 | 否 |
| `EnqueueLast(IReadOnlyList<Track> tracks)` | 忽略空集合；将 `tracks` 按原顺序追加至 `UpNextTracks` 末尾，刷新 Gapless | 否 | 否 |
| `MoveUpNextTracksCommand(MoveTracksArgs args)` | 支持单选/多选拖拽重排（按 `ReferenceEqualityComparer` 与降序删源 + 顺序插入，逻辑同 `PlaylistViewModel.MoveTracks`），刷新 Gapless | 否 | 否 |
| `RemoveUpNextTrackCommand(int index)` | 越界防御；移除 `UpNextTracks[index]`，不打断当前播放，刷新 Gapless | 否 | 否 |
| `ClearUpNextCommand` | 清空 `UpNextTracks`；不打断当前播放（含当前正在播的 `ActiveUpNextTrack`），刷新 Gapless | 否 | 否 |
| `PlayUpNextAtCommand(int index)` | **设计决定（温和模式）**：仅将 `UpNextTracks[index]` 移出待播区并立即作为 `ActiveUpNextTrack` 播放，**保留排在它前面的其余插队曲**（不连带静默删除，防误操作）；若播放失败自动跳过到下一首（最多连跳 3 次） | 是 | 否 |
| `NextTrackCommand`（容器级，`CanNextTrack`） | 见下方 `CanNextTrack` / `CanPreviousTrack` 统一口径：优先弹出 `UpNextTracks[0]` 播放；否则清 `ActiveUpNextTrack` 并由 `CurrentPlaylist` 顺接 `CalculateNextIndex()` | 是 | 否 |
| `PrevTrackCommand`（容器级，`CanPreviousTrack`） | 若 `IsPlayingUpNext` 且 `CurrentPlaylist` 存在有效锚点（`HasCurrentTrack`），清 `ActiveUpNextTrack` 并重播锚点曲 `CurrentPlaylist.Queue[CurrentIndex]`；若 `IsPlayingUpNext` 且无锚点，重播当前 `ActiveUpNextTrack`；否则委托 `CurrentPlaylist.PrevTrackCommand` | 是 | 否 |

#### `CanNextTrack` / `CanPreviousTrack` 统一判定口径（容器级与 `PlaylistViewModel` 同源）
- **`CanNextTrack`**：
  1. 若 `HasUpNextTracks`（`UpNextTracks.Count > 0`）→ **`true`**（即使处于空闲态且当前是空「默认歌单」，点「下一首」也可直接弹出并起播 `UpNextTracks[0]`，消除“空默认歌单 vs null 歌单”的行为割裂）；
  2. 否则若 `IsPlayingUpNext` → **`CurrentPlaylist is { Queue.Count: > 0 }`**（若原歌单非空，哪怕锚点已被删成 `CurrentIndex == -1`，点「下一首」也会清插队态并顺接到 `CalculateNextIndex()` → `Queue[0]`，与自然播完/Gapless 一致；若原歌单为空或 `null`，则明确返回 `false` 禁用按钮与 SMTC Next）；
  3. 否则（无插队曲且未播插队曲）→ **`CurrentPlaylist?.HasCurrentTrack == true`**（100% 兼容既有 650 条单元测试）。
- **`CanPreviousTrack`**：
  1. 若 `IsPlayingUpNext` → **`true`**（有锚点回锚点，无锚点重播当前插队曲）；
  2. 否则 → **`CurrentPlaylist?.HasCurrentTrack == true`**。
- `PlaylistViewModel.NextTrackCommand` / `PrevTrackCommand` 自身在 `IsActivePlaylist && Container is not null` 时使用同一套判定，并在 `UpNextTracks` / `ActiveUpNextTrack` 变更时同步 `NotifyCanExecuteChanged()`，保证冻结的 `D-player.WinUI`、WPF `PlayerBar`、SMTC、托盘与快捷键四端口径完全一致。

#### 完整推进真值表（覆盖 Repeat × Shuffle × UpNext × 触发方式）
| 触发方式 | `RepeatMode` | `UpNextTracks.Count > 0` | 当前态 | 结果 |
|---|---|---|---|---|
| 自动播完 (`TrackEnded` / Gapless) | `One` | 任意 | 播插队曲 `X` | 重播 `X`（不消耗 `UpNext`） |
| 自动播完 (`TrackEnded` / Gapless) | `One` | 任意 | 播歌单曲 `T_i` | 重播 `T_i`（不消耗 `UpNext`） |
| 自动播完 (`TrackEnded` / Gapless) | `Off` / `List` | **是** | 任意 | **弹出 `UpNext[0]` 播放**，设 `ActiveUpNextTrack`，**保持 `CurrentIndex` 锚点不动**（Shuffle 亦不打乱） |
| 自动播完 (`TrackEnded` / Gapless) | `Off` / `List` | 否 | 播插队曲 `X` | 清 `ActiveUpNextTrack = null`，若存在 `CurrentPlaylist` 则按其 `CalculateNextIndex()`（顺序 `CurrentIndex+1` / 随机 / 列表循环）接回原列表；若返回 `-1` 或无活跃歌单则自然停止 |
| 自动播完 (`TrackEnded` / Gapless) | `Off` / `List` | 否 | 播歌单曲 `T_i` | 原有逻辑不变 |
| 手动下一首 (`NextTrack`) | **任意（含 `One`）** | **是** | 任意 | **弹出 `UpNext[0]` 播放**，设 `ActiveUpNextTrack`，保持 `CurrentIndex` 锚点不动 |
| 手动下一首 (`NextTrack`) | **任意（含 `One`）** | 否 | 任意 | 清 `ActiveUpNextTrack = null`，按 `CurrentPlaylist.CalculateNextIndex()` 跳下一首 |
| 手动上一首 (`PrevTrack`) | 任意 | 任意 | 播插队曲 `X` | 若 `CurrentPlaylist.HasCurrentTrack` → 清 `ActiveUpNextTrack = null` 并回到锚点曲 `Queue[CurrentIndex]`；否则重播 `X` |
| 手动上一首 (`PrevTrack`) | 任意 | 任意 | 播歌单曲 `T_i` | 原有 `CalculatePrevIndex()` 逻辑不变 |
| 双击歌单 / 音乐库 / 抽屉底层列表 | 任意 | 任意 | 任意 | 清 `ActiveUpNextTrack = null`，播放被双击曲目；**保留 `UpNextTracks` 待播队列不清空** |
| 删除当前活跃歌单 (`RemovePlaylist`) | 任意 | 任意 | 任意 | **统一执行** `_player.Stop()` + `_player.Unload()` + 递增 `_playbackEpoch` + `ActiveUpNextTrack = null`（**保留 `UpNextTracks`**）；若尚有其余歌单则 `CurrentPlaylistId = ""`（孤立态）；若删除的是最后一个歌单，保持既有契约重建空「默认歌单」并令 `CurrentPlaylistId = rebuilt.Id`（库播放活跃时除外） |
| 播插队曲期间删除原歌单锚点行 (`RemoveTrack(CurrentIndex)`) | 任意 | 任意 | 播插队曲 `X` | **不打断 `X` 播放**；锚点退回 `index - 1`（原 `index == 0` 时为 `-1`，插队结束后 `CurrentIndex + 1 == 0` 恰好顺接原下一首） |
| 播插队曲期间清空原歌单 (`ClearQueue`) | 任意 | 任意 | 播插队曲 `X` | **不打断 `X` 播放**；仅清空底层 `Queue` 并置 `CurrentIndex = -1`，刷新 Gapless 预装 |

#### 连续播放失败保护（防死循环）
- `PlayUpNextTrackCoreAsync(Track track, int skipCount = 0)` 若 `LoadAsync` 抛异常：
  - 若 `skipCount + 1 >= 3` → 停止播放、清 `ActiveUpNextTrack = null`；
  - 否则优先弹出下一个 `UpNextTracks[0]` 递归 `skipCount + 1`；若 `UpNextTracks` 已空，回落 `CurrentPlaylist?.AdvanceAfterUpNextFailureAsync(skipCount + 1)`。
- 相反，若 `PlaylistViewModel.PlayTrackAtAsync` 失败，仍走 `CalculateNextIndex(failedIndex)`（不会重复消耗刚失败的索引）。

### 4.3 无缝播放（Gapless）与 UpNext 联动（`PlaylistViewModel.Gapless.cs` + `PlaylistsViewModel.UpNext.cs`）

#### 当存在活跃 `CurrentPlaylist` 时（常规路径，99.9% 场景）
`PlaylistViewModel.Gapless.cs` 将原先只返回 `int` 的预装候选升级为内部结构：
```csharp
private readonly record struct GaplessCandidate(
    Track Track,
    bool IsFromUpNext,
    bool IsActiveUpNextRepeatOne,
    int PlaylistIndex);
```
1. `PeekNextGaplessCandidate()`：
   - 若 `RepeatMode == RepeatMode.One`：
     - 若 `Container?.ActiveUpNextTrack is { } activeUpNext` → 返回 `new GaplessCandidate(activeUpNext, IsFromUpNext: false, IsActiveUpNextRepeatOne: true, PlaylistIndex: -1)`；
     - 否则若 `HasCurrentTrack` → 返回 `new GaplessCandidate(Queue[CurrentIndex], false, false, CurrentIndex)`。
   - 否则若 `Container?.UpNextTracks is { Count: > 0 } upNext`：
     - 返回 `new GaplessCandidate(upNext[0], IsFromUpNext: true, IsActiveUpNextRepeatOne: false, PlaylistIndex: -1)`（**不消耗、不破坏 `_plannedShuffleTrack`**）。
   - 否则：沿用 `PeekNextIndex()`，但同步将 **`RefreshGaplessNextTrack()` 与 `PeekNextIndex()` 两处**的 `!HasCurrentTrack` 守卫均放宽为 `if (!HasCurrentTrack && !(Container?.IsPlayingUpNext ?? false))`：当正在播插队曲且原歌单锚点因删除退回 `CurrentIndex == -1`、而 `Queue.Count > 0` 时，顺序模式 `-1 + 1 = 0` 会准确预装 `Queue[0]`，随机模式则按 `_shuffleHistory` 正常抽签。
2. **`PlayLibraryTracksAsync` 与外部插队切歌的 Gapless 衔接纪律**：
   - `PlaylistsViewModel.PlayLibraryTracksAsync` 在进入 `_libraryPlayback.BeginQueueBatch()` 之前必须先清除 `ActiveUpNextTrack`（调用 `ClearActiveUpNextTrack()`），防止「库播放活跃 + 正在播插队曲」时切专辑导致 `EndQueueBatch()` 在 `PlayTrackAtCommand` 之前误触发一次多余的 `SetNextTrackAsync`（严格满足 `PlaylistViewModelGaplessTests` 既有回归断言）。
   - `PlaylistViewModel` 暴露内部钩子 `internal void CancelGaplessForExternalPlay(bool clearPlayer)`（递增 `_gaplessSessionToken` 并调用 `CancelArmedGaplessPlan(clearPlayer)`）；`PlayUpNextTrackCoreAsync` 在 `await _metadataReader.ReadAsync` 之前必须先调用它，阻断读标签窗口内迟到的旧链 `GaplessTransitioned` 篡改原歌单 `CurrentIndex`。
3. `RefreshGaplessNextTrack()` 额外记录 `_armedIsFromUpNext` 与 `_armedIsActiveUpNextRepeatOne`；复用 `_armedFilePath` 去重时同时比对来源类型（防止原歌单下一首与插队首曲恰好是同一文件路径时误把 `IsFromUpNext` 当成原歌单曲目而不弹出 `UpNext[0]`！）。
4. `HandleGaplessTransitioned(Track actualTrack)`：
   - 若 `_armedIsActiveUpNextRepeatOne`：更新 `Container.UpdateActiveUpNextMetadata(actualTrack)`，保持 `CurrentIndex` 不动，清空本地跟踪并重装下一轮；
   - 若 `_armedIsFromUpNext`：调用 `Container.ConsumeArmedUpNextTrack(_armedQueueTrack, actualTrack)`（按引用从 `UpNextTracks` 移除并设为 `ActiveUpNextTrack`），**不动 `CurrentIndex`**，清空本地跟踪并重装下一轮；
   - 否则（普通原歌单曲目）：先调用 `Container?.ClearActiveUpNextTrack()`（若刚从插队曲无缝切回原歌单），再走原有 `CurrentIndex = nextIndex` + `_shuffleHistory` + 元数据合并 + 重装流程。
5. `HandlePlayerStateChangedForGapless(PlayState.Playing)` 同样把 `HasCurrentTrack` 条件放宽为 `HasCurrentTrack || (Container?.IsPlayingUpNext ?? false)`，确保断点续播停在插队曲、用户按 `▶` 后立即触发下一首预装。

#### 当 `CurrentPlaylist == null` 且 `IsPlayingUpNext == true` 时（孤立插队兜底路径）
- `PlaylistsViewModel.UpNext.cs` 订阅 `_player.TrackEnded`、`_player.GaplessTransitioned`、`_player.StateChanged`（并在 `CompleteCleanupAsync` 中解绑）：
  - **严格互斥守卫**：入口第一行 `if (CurrentPlaylist is not null) return;` —— 只要有活跃歌单，完全交由 `CurrentPlaylist` 处理，零双重触发风险；
  - 仅在 `CurrentPlaylist is null && IsPlayingUpNext` 时：负责 `RepeatMode.One` 重播、`UpNext[0]` 弹出推进与极简 Gapless 预装。

### 4.4 `MainViewModel` 抽屉壳级状态与传输门面（`D-player.Core/ViewModels/MainViewModel.cs`）
- 新增壳级状态（与 `IsLibraryViewActive` 同层级，不持久化，每次启动默认收起）：
  ```csharp
  [ObservableProperty]
  private bool _isPlayQueueOpen;

  [RelayCommand]
  private void TogglePlayQueue() => IsPlayQueueOpen = !IsPlayQueueOpen;

  public void ClosePlayQueue() => IsPlayQueueOpen = false;
  ```
- 传输门面增强：
  - `CanPlayOrPause` 增加 `|| Playlists.HasUpNextTracks`；
  - `StartFallbackPlaylistPlayback()`：当 `ResolveFallbackPlayPlaylist()` 为 null 且 `Playlists.HasUpNextTracks` 时，触发 `Playlists.PlayUpNextAtCommand.Execute(0)`；
  - `CanPreviousTrack` / `CanNextTrack` / `PreviousTrack()` / `NextTrack()` 改为代理到 `Playlists.CanPreviousTrack` / `Playlists.CanNextTrack` / `Playlists.PrevTrackCommand` / `Playlists.NextTrackCommand`，确保快捷键、SMTC、托盘与 `PlayerBar` 在插队态与无歌单态完全同源。
- `LibraryViewModel` 新增两个轻量转发方法（~10 LOC），避免 `LibraryView` 直接越级摸 `PlaylistsViewModel` 以外的内部细节：
  - `public void EnqueueNext(IReadOnlyList<Track> tracks) => _playlists.EnqueueNext(tracks);`
  - `public void EnqueueLast(IReadOnlyList<Track> tracks) => _playlists.EnqueueLast(tracks);`

### 4.5 快捷键扩展（`D-player.Core/Models/WindowShortcutAction.cs`）
- `ShortcutKey` 新增：`L`、`Escape`。
- `ShortcutFocusContext` 新增默认参数字段：`bool IsPlayQueueOpen = false`（末尾带默认值，100% 源码兼容既有单元测试）。
- `WindowShortcutAction` 新增：`TogglePlayQueue`、`ClosePlayQueue`。
- `WindowShortcutResolver.Resolve` 新增两条规则：
  - `(ShortcutKey.L, ShortcutModifiers.Control)` → `context.IsRepeat ? None : TogglePlayQueue`（已受顶层 `IsBlockedByModalOrMenu` 保护）；
  - `(ShortcutKey.Escape, ShortcutModifiers.None)` → `context.IsRepeat || !context.IsPlayQueueOpen ? None : ClosePlayQueue`（抽屉以暗色遮罩盖住主内容区时，按 `Esc` 优先关闭抽屉，不穿透清空遮罩下不可见的搜索框；仅抽屉未打开且焦点在搜索框内时由 `SearchBox_PreviewKeyDown` 清空搜索；若 `VolumePopup` 打开，打开抽屉时本就会主动关闭它，且 `MainWindow` 在构造上下文时若 `VolumePopup` 仍打开可交回 `PlayerBar` 处理）。
- `WindowShortcutCatalog.Groups` 的「导航与列表」分组同步追加：
  - `new("Ctrl + L", "打开 / 收起正在播放队列", [WindowShortcutAction.TogglePlayQueue])`
  - `new("Esc", "关闭队列抽屉 / 清空搜索", [WindowShortcutAction.ClosePlayQueue])`（替换原仅说明清空搜索的条目，保持设置页「快捷键」目录与枚举防漂移测试 100% 一致）。

---

## 5. WPF 界面与交互设计

### 5.1 矢量图标与共享右键菜单样式

1. **`Themes/Icons.xaml`**：新增 Lucide `list-music` 风格描边图标：
   ```xml
   <!-- 正在播放队列（Phase 38）：Lucide list-music 风格 -->
   <Geometry x:Key="Icon.PlayQueue">M3,6 H15 M3,12 H15 M3,18 H11 M19,10 V18 M19,18 A2,2 0 1 1 15,18 A2,2 0 1 1 19,18 M19,10 L22,11</Geometry>
   ```
   （实现时验证 18×18 viewbox 清晰度，若细节过密可采用更利落的 3 条横线 + 右下音符/播放小三角简化版，保证在 100% / 125% / 150% DPI 下像素锐利）。

2. **`Themes/Controls.xaml`**：将 `LibraryView.xaml` 现有的无白边深色右键菜单样式提升为全应用可复用的命名资源：
   - `DarkMenuItemStyle`
   - `DarkMenuSeparatorStyle`
   - `DarkContextMenuStyle`
   供 `LibraryView.xaml`、`PlaylistView.xaml`、`PlayQueueDrawer.xaml` 三处统一引用，消除重复模板。

### 5.2 `PlayerBar` 队列入口按钮与三档窄窗布局（`PlayerBar.xaml` + `PlayerBar.Layout.cs`）

- **按钮位置**：放在居中传输控制组内，紧邻 `[循环]` 右侧（第 6 枚按钮）：
  ```
  [上一首]  (播放/暂停)  [下一首]  [随机]  [循环]  [队列≡]
  ```
- **视觉状态**：
  - `Command="{Binding DataContext.TogglePlayQueueCommand, RelativeSource={RelativeSource AncestorType=Window}}"`
  - `Focusable="False"`、`AutomationProperties.Name="正在播放队列"`、`ToolTip="正在播放队列 (Ctrl+L)"`
  - 图标 `Stroke` 绑定 `MainViewModel.IsPlayQueueOpen` 经 `BoolToAccentBrushConverter`：抽屉打开时紫色高亮，收起时 `ForegroundPrimary`；
  - 按钮右上角叠加一个极简紫色胶囊徽标（`IsHitTestVisible="False"`），仅在 `Playlists.HasUpNextTracks == true` 时显示 `Playlists.UpNextBadgeText`（`1`~`99+`），一眼辨识当前是否有插队曲在排队。
- **传输按钮绑定升级**：
  - `PrevTrackButton` / `NextTrackButton` 改为绑定 `DataContext.Playlists.PrevTrackCommand` / `DataContext.Playlists.NextTrackCommand`；
  - 圆形播放键在 `CurrentTrack == null` 时改为调用 `DataContext.TogglePlayPauseCommand`（或在 `MainViewModel` 暴露 `[RelayCommand] TogglePlayPause()`），统一覆盖「音乐库视图 `ViewedPlaylist == null`」与「仅 `UpNext` 非空」两种首播兜底场景！
- **三档响应式布局精确防撞数学（抽离至 `Views/Controls/PlayerBar.Layout.cs`，同时让 `PlayerBar.xaml.cs` 降至 ~520 LOC，远离 600 LOC 红线）**：
  - 居中 6 按钮中，圆形播放键始终保持 `48×48`，其余 5 枚辅助键（上一首、下一首、随机、循环、队列）随窗宽三档收放，外层 `Margin="16,8"`（横向扣 `32px`）：
    - **宽窗（`Width >= 850px`）**：5 辅助键 `42×42` + `6px` 间距 → 居中组 `C = 42×5 + 48 + 6×5 = 288px`；右侧音量条 `100px` + `8px` 间距 → `R = 252px`。`850px` 时单侧余量 `(818 - 288)/2 = 265px > 252px`（间隙 `13px`）。
    - **中窗（`715px <= Width < 850px`）**：5 辅助键 `40×40` + `4px` 间距 → 居中组 `C = 40×5 + 48 + 4×5 = 268px`；右侧音量条 `56px` + `2px` 间距 → `R = 190px`。`715px` 时单侧余量 `(683 - 268)/2 = 207.5px > 190px`（间隙 `17.5px`）。
    - **窄窗（`600px <= Width < 715px`）**：5 辅助键 `38×38` + `2px` 间距 → 居中组 `C = 38×5 + 48 + 2×5 = 248px`；右侧折叠音量条走悬停胶囊 → `R = 134px`。`MinWidth = 600px` 时单侧余量 `(568 - 248)/2 = 160px > 134px`（间隙 `26px`，零碰撞！）。
  - 打开抽屉时如 `VolumePopup` 或输出设备菜单处于打开态，可自动让彼此互不打架（`PlayerBar` 点击输出菜单或设置/均衡器按钮时，若抽屉打开不强行关闭或按需收起；点击队列按钮时主动关闭 `VolumePopup` 与 `_activeOutputMenu`）。

### 5.3 正在播放队列覆盖抽屉（`Views/Controls/PlayQueueDrawer.xaml(.cs)`）

#### 宿主层级（`Views/MainWindow.xaml`）
在 `Grid.Row="1"` 中，紧随 `ContentGrid` 之后叠加一层同级控件：
```xml
<controls:PlayQueueDrawer x:Name="PlayQueueDrawerOverlay"
                          Grid.Row="1"
                          DataContext="{Binding}"
                          Visibility="{Binding IsPlayQueueOpen, Converter={StaticResource BoolToVisibility}}"/>
```
- **为何用窗口内覆盖层而非 WPF `Popup`**：共享主窗口 `AdornerLayer`（直接复用 `DropInsertionAdorner` 紫色拖拽插入线）、共享快捷键隧道事件路由、不出现 Win32 Popup 脱离窗口层级/拖拽失焦/高 DPI 偏移等问题，且严格停在 `TitleBar` 下方、`PlayerBar` 上方。
- **点击外部轻收起（Light Dismiss）**：底层透明/半透明暗色遮罩 `Border Background="#55000000"`，左键点击即执行 `MainViewModel.ClosePlayQueue()`。
- **右侧抽屉面板**：
  - `HorizontalAlignment="Right"`、`VerticalAlignment="Stretch"`、`Width="340"`（窄窗下动态约束 `Math.Min(340, Math.Max(260, ActualWidth - 48))`）；
  - 背景 `BackgroundSecondary`（`#2A2A3C`），左边框 `1px BackgroundTertiary`（`#3E3E52`），左侧轻微深色投影区分层级；
  - `UseLayoutRounding="True"`、`SnapsToDevicePixels="True"`。

#### 抽屉内部 4 行结构
```
Row 0 (Auto) : 顶栏 —— 标题「正在播放队列」 + 右上角关闭按钮 [×] (Focusable="False")
Row 1 (Auto) : 「正在播放」区块（Player.CurrentTrack != null 时可见）
               紫色 ▶ 图标 + 歌名（AccentPrimary）+ 可选「插队」紫色细边框胶囊标签 + 副标题（艺术家）+ 右侧时长
Row 2 (Auto) : 「接下来播放」区块（Playlists.HasUpNextTracks == true 时可见）
               标题「接下来播放 (N)」 + 右上角「清空插队」文字按钮 (Focusable="False")
               独立虚拟化 ListBox（SelectionMode="Extended"，MaxHeight 动态取抽屉高度的 34%、最小 96px）
                 - 每行：序号 | 标题 + 艺术家（双行紧凑，CharacterEllipsis） | 时长 | 行末 [×] 移除按钮
                 - 双击行 → Playlists.PlayUpNextAtCommand(index)
                 - 内部拖拽重排（支持多选 + VisualTreeHelpers.ShowAdorner 紫色插入线）→ Playlists.MoveUpNextTracksCommand
                 - Delete 键 → 移除选中项（倒序移除多选项，无需确认弹窗）；Enter 键 → 播放选中项
Row 3 (*)    : 「当前播放列表」区块（占满剩余高度）
               标题「当前播放列表 · {来源名} ({M})」 + 右侧状态/操作：
                 - 若来源为临时音乐库队列（IsCurrentPlaylistEditableInDrawer == true）：显示「清空」按钮，行末显示 [×] 按钮，允许内部拖拽重排（MoveTracksCommand）与 Delete 键移除（不弹确认框）
                 - 若来源为已保存/文件夹歌单：右侧显示柔和标签「歌单（只读）」，不显示行末 [×] 与清空按钮，禁止拖拽重排（绝不误改原歌单）
               独立虚拟化 ListBox（ItemsSource="{Binding Playlists.CurrentPlaylist.Queue}"）：
                 - 每行：位置号 / 紫色 ▶ 标记（仅当 !Playlists.IsPlayingUpNext && i == CurrentIndex 时点亮，标题同步变紫） | 标题 + 艺术家 | 时长 | 可选行末 [×]
                 - 双击行 → Playlists.HandleDoubleClickPlay(CurrentPlaylist, index)
                 - 右键菜单（DarkContextMenuStyle）：「下一首播放」、「加入队列末尾」
                 - 打开抽屉时（IsVisibleChanged → true）自动 `ScrollIntoView` 当前播到行，方便一眼看到当前位置与后续曲目
```
- **整体空态**：当 `Player.CurrentTrack == null && !Playlists.HasUpNextTracks && (Playlists.CurrentPlaylist?.Queue.Count ?? 0) == 0` 时，抽屉主区居中显示温和提示「当前播放队列为空」「双击歌单或音乐库中的曲目即可开始播放」。
- **焦点生命周期（双向防穿透与防泄漏）**：
  - 当 `IsPlayQueueOpen` 从 `false → true`（打开抽屉）时，主动调用 `Keyboard.ClearFocus()`（并收起 `PlayerBar` 的 `VolumePopup` / 输出设备菜单），防止焦点残留在被暗色遮罩盖住的 `LibraryView.SearchBox` 上导致盲打文字、拦截 `Space`/`←/→` 或让 `Esc` 误清空底层搜索；
  - 当 `IsPlayQueueOpen` 从 `true → false`（关闭抽屉）且 `PlayQueueDrawerOverlay.IsKeyboardFocusWithin` 时，主动调用 `Keyboard.ClearFocus()`，避免焦点遗留在隐藏的 `ListBoxItem` 上拦截后续快捷键。

### 5.4 `PlaylistView` 与 `LibraryView` 联动改动

1. **`PlaylistView.xaml.cs` 行高亮同步（~5 行改动）**：
   - `RefreshCurrentIndicator()` 中的高亮条件改为：
     ```csharp
     bool isCurrent = _vm.IsActivePlaylist
         && !(_vm.Container?.IsPlayingUpNext ?? false)
         && (i == _vm.CurrentIndex);
     ```
   - 同时订阅 `PlaylistsViewModel.PropertyChanged`（监听 `IsPlayingUpNext`）或由 `PlaylistViewModel` 转发 `IsPlayingUpNext` 变更通知（更低耦合：在 `PlaylistsViewModel.OnActiveUpNextTrackChanged` 调用 `CurrentPlaylist?.NotifyUpNextStateChanged()`，触发 `PlaylistViewModel` 上的 `IsCurrentTrackHighlighted` 变更通知！这样 `PlaylistView` 只监听自己的 `_vm.PropertyChanged`，零跨级耦合！）。
   - 效果：播插队曲期间原歌单行自动熄灭 `▶`，插队播完回到原歌单瞬间重新亮起。

2. **`PlaylistView` 右键菜单（新增 `Views/Controls/PlaylistView.ContextMenu.cs`，~60 LOC；`PlaylistView.xaml.cs` 维持 569 LOC 不超线）**：
   - 在 `PlaylistView.xaml` 的 `QueueList.ItemContainerStyle` 上挂载 `DarkContextMenuStyle` 右键菜单：
     - 「下一首播放」
     - 「加入队列末尾」
   - 多选智能解析：若右键点击的行本身已被选中且当前 `SelectedItems.Count >= 2`，按列表升序批量收集所有选中曲目；否则仅收集右键命中的单行曲目（同时单选该行便于视觉反馈）。

3. **`LibraryView` 行高亮对齐与右键菜单（`LibraryView.xaml.cs` 微调 4 行 + 新增 `Views/Controls/LibraryView.QueueMenu.cs`，~55 LOC；`LibraryView.xaml.cs` 约 527 LOC 远低于 600 LOC）**：
   - **行 `▶` 高亮三端对齐**：在 `LibraryView.xaml.cs` 的 `OnPlaylistsPropertyChanged` 追加监听 `nameof(PlaylistsViewModel.IsPlayingUpNext)`，并在 `RefreshTrackIndicator()` 加上 `&& !_playlists.IsPlayingUpNext` 守卫——播放插队曲期间，`PlaylistView`、`LibraryView`、抽屉底部列表三处一致熄灭原列表 `▶`，仅在抽屉顶部「正在播放」与右栏 `TrackInfoView` 展示当前插队曲。
   - **右键菜单补齐**：全部 5 处既有右键菜单（`AlbumTileTemplate`、`TrackRowTemplate`、`LibraryAlbum` 搜索行、`Track` 搜索行、专辑详情头部）统一切换到 `DarkContextMenuStyle`，并补齐为：
     - 「下一首播放」
     - 「加入队列末尾」
     - `Separator`（`DarkMenuSeparatorStyle`）
     - 「加入歌单…」
   - 额外补全：`ArtistsList` 与 `LibraryArtist` 搜索行也可顺带支持右键「下一首播放 / 加入队列末尾」（按艺术家下全部曲目顺序入队），保持整个音乐库体验完整一致。

---

## 6. 明确留给构建者（Implementation Plan）的细节

- `Icon.PlayQueue` 精确 SVG 路径微调（遵循 `Themes/Icons.xaml` 24×24 viewbox、`StrokeThickness=1.75`、Lucide 描边规范）。
- 抽屉内行高、字号（标题 `12px`、艺术家 `11px`）、边框/投影 alpha 值的视觉打磨。
- 抽屉内 `ListBox` 拖拽逻辑与 `PlaylistView` 的共享抽取方式（可直接复用 `VisualTreeHelpers.ComputeInsertIndex / ShowAdorner / HideAdorner`，自定义独立 DataObject 格式 `DPlayer.UpNextItems` 与 `DPlayer.DrawerCurrentItems`，互不干扰且不响应外部 `FileDrop`）。
- 抽屉「正在播放」与「当前播放列表」行内 `CurrentIndex` 滚动对齐的具体 `DispatcherPriority.Loaded` 调度实现。

---

## 7. 验证与验收计划

1. **Core 单元测试（xUnit v3 + NSubstitute，纯 `net11.0-windows`）**：
   - `UpNext` 基础操作：`EnqueueNext`（单曲/多曲插头保序）、`EnqueueLast`（追加末尾）、`MoveUpNextTracks`（单选/多选上移/下移/边界 no-op）、`RemoveUpNextTrack`、`ClearUpNext`、`PlayUpNextAt`（温和保留其余插队曲）、`UpNextBadgeText`（0 / 1 / 99 / 100→99+）。
   - 推进真值表全覆盖：`RepeatOff / RepeatList / RepeatOne` × `Shuffle Off / On` × `TrackEnded / NextTrack / PrevTrack` × `有/无 UpNext` × `有/无 CurrentPlaylist`（孤立插队兜底）。
   - Gapless 联动测试：插队进入即时替换 `SetNextTrackAsync`；`GaplessTransitioned` 消费插队曲不移动原歌单 `CurrentIndex`；插队首曲与原歌单下一首同路径不误判；插队耗尽后无缝切回原歌单并重装后续；`RepeatOne` 下插队曲无缝循环。
   - 并发令牌抢占测试：在途 `PlayTrackAtAsync` 与 `PlayUpNextAtAsync` 交错时旧调用静默放弃；播插队曲期间删原歌单锚点行不打断插队播放且锚点精准退位。
   - 持久化与断点续播测试：`QueueState` 序列化/反序列化向后兼容（旧 v3 文件缺 `UpNextItems` / `ActiveUpNextPath`）；`JsonContractParityTests` 反射与源生成契约一致；重启后 `ActiveUpNextPath` 匹配 `LastPlayedPath` 无弹窗断点就位。
   - 快捷键测试：`Ctrl+L` 解析与连发抑制、`Esc` 仅在抽屉打开且非文本焦点时关闭、`WindowShortcutCatalog` 枚举防漂移校验通过。
2. **全量门禁与审计**：
   - `tools/verify-gates.ps1 -Full -Audio`（Gate 1 编译 0/0、Gate 2 全部默认测试 + 9 条真实音频测试、Gate 3 冻结 WinUI 编译 0/0）。
   - `Invoke-CouplingAudit.ps1`（`M2=0`、`M3=0`、`M4=25`、`M5` 零新增 `>600 LOC`、`M6=none`）。
   - 静态扫描零 `#pragma warning disable` / `NoWarn`，`D-player.WinUI/` 零 diff。
3. **真实 WPF GUI / UIA 实测验收**：
   - 使用隔离用户数据目录 + `DPLAYER_SKIP_SHELL_REGISTRATION=1` 启动真实进程，验证：
     - `600×500` 极窄窗、`800×650` 默认窗、`1000×720` 宽窗下 `PlayerBar` 6 枚传输键与右侧按钮组零重叠；
     - 音乐库右键「下一首播放 / 加入队列末尾」→ 队列按钮徽标数字实时更新 → 打开抽屉可见三段结构 → 拖拽重排 / 行末 `×` 移除 / 双击插队曲播放 / 双击底层列表跳转 / `Esc` 与点遮罩关闭 / `Ctrl+L` 切换；
     - 切到已保存歌单时确认抽屉底部呈只读态、绝不误改原歌单；
     - 在「设置 → 快捷键」弹窗核对 `Ctrl + L` 与 `Esc` 已同源列出。
   - 补齐 `docs/PHASE38-ACCEPTANCE.md` 并重新发布 Release 单文件 `D-player.exe`（在用户确认未运行进程后）。
