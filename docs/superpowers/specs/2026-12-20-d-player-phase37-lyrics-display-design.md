# Phase 37 设计文档：本地歌词显示与右栏折叠封面布局（Core + WPF）

- **状态**：已交付并验收（2026-12-20）
- **日期**：2026-12-20
- **范围**：`D-player.Core`（纯模型、LRC/内嵌解析器、`ILyricsService`、`AppSettings.TrackInfoCoverCollapsed`、`PlayerViewModel.Lyrics.cs`）+ WPF 主壳（`Views/Controls/TrackInfoView.xaml(.cs)`、`Themes/Icons.xaml`）
- **基线**：`master`（`f345b07`），测试基线 **605 默认 + 9 真实音频 = 614**

---

## 1. 意图与背景

用户在日常本地 Hi-Fi 听歌时希望查看歌词，且个人曲库中大多数歌曲已自带歌词（同目录 `.lrc` 文件或音频内嵌标签）。阶段 31～36 已完成三态音频输出、无缝播放、SMTC 系统媒体集成、快捷键与托盘，右侧 `TrackInfoView` 目前展示封面、标题/艺术家/专辑/采样率和底部 `120px` 频谱图，中间区域在大窗下存在较多留白。

本阶段以**纯本地、零网络、零新依赖**的方式，在右栏曲目信息与频谱图之间接入同步/非同步歌词显示，并通过轻量可持久化的「收起/展开封面」切换解决默认 `650px` 矮窗下的歌词视野问题。

---

## 2. 目标、非目标与硬约束

### 2.1 目标
- **纯本地歌词读取**：同目录同名 `<stem>.lrc`（支持 UTF-8 / UTF-16 BOM / GBK 自动探测）优先于音频内嵌标签（复用已引入的 `z440.atl.core 8.1.0` 读取 `ATL.Track.Lyrics`：原生同步标签、内嵌 LRC 文本与纯文本兜底）。
- **双语与增强格式兼容**：同一有效时间戳的多行文本合并为一条 `LyricLine`（主行 + 译文副行同亮）；自动过滤独立 `"//"` 占位译文重复行及行内增强 `<mm:ss.xx>` 逐字时间戳。
- **右栏稳态三段布局 + 轻量折叠封面**：默认维持现有封面尺寸，切歌零跳动；提供可持久化的顶部「收起/展开封面」按钮（`AppSettings.TrackInfoCoverCollapsed`，默认 `false`），收起后顶部变为 `40px` 小封面 + 单行标题/艺术家条，释放约 `200px` 高度给歌词。
- **顺手的播放同步交互**：
  - 随 30 Hz `Position` 更新做 `O(log N)` 二分查找，仅在活动行索引真正变化时翻转旧/新两行的 `IsActive` 通知；
  - `CompositionTarget.Rendering` 驱动 `220ms` cubic-out 平滑居中滚动；
  - 鼠标滚轮翻看或拖动滚动条拇指时暂停自动跟随 `4s`，绝不抢滚动条；
  - 单击同步歌词行立即取消手动翻看暂停态并调用 `PlayerViewModel.SeekTo` 跳转播放位置；
  - 非同步纯文本歌词支持静默滚动阅读；无歌词时保持干净留白。
- **防隐形焦点陷阱**：折叠/展开按钮、`ScrollViewer`、`ItemsControl` 及可点击歌词行全部设置 `Focusable="False"` / `IsTabStop="False"`，保证 `Space`、`←/→` 等主窗口快捷键不被截获。

### 2.2 非目标
- 不做联网歌词搜索、下载、歌词服务器接口或自动写入 `.lrc` 文件。
- 不做桌面悬浮/OSD 歌词窗口、卡拉 OK 逐字高亮动画或歌词编辑器。
- 不做手动时间偏移微调 UI（但自动解析并应用 `.lrc` / 内嵌元数据中的 `[offset:±ms]`）。
- 不将歌词文本写入 `library-cache.json` 或 `Track` record（按当前曲目惰性加载，避免膨胀缓存与内存）。
- 不扩张 `IPlaybackService`（`M4` 维持 `25` 成员）。

### 2.3 硬约束
- 零新增 NuGet 包（`z440.atl.core 8.1.0` 已归口 `D-player.Core`）。
- `D-player.Core` 与 `Tests` 保持 `net11.0-windows`（100% WPF-free）。
- `Views/Controls/PlayerBar.xaml.cs`（`590 LOC`）、`Views/Dialogs/SettingsDialog.xaml.cs`（`540 LOC`）与冻结的 `D-player.WinUI/` 保持 **0 行改动**。
- 耦合审计：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC` 文件、`M6 = none`。
- 全仓手写源码零 `#pragma warning disable` / `NoWarn`。

---

## 3. 备选方案与选型

1. **方案一：有歌词时自动缩小封面**
   - 切到有歌词的曲目自动缩小顶部封面，无歌词恢复大封面。
   - **未采用原因**：在带歌词与无歌词曲目间切换时封面尺寸频繁跳动，破坏视觉稳定性。
2. **方案二：纯稳态三段式（不加折叠按钮）**
   - 保持封面尺寸不变，仅利用信息区与频谱间自然剩余高度显示歌词。
   - **未采用原因**：默认 `650px` 窗高且开启 `120px` 频谱时，中间剩余仅约 `100px`（约 3 行歌词），矮窗阅读局促。
3. **方案三（用户选定）：稳态三段式 + 轻量「收起/展开封面」切换**
   - 默认外观与方案二完全一致、切歌零跳动；矮窗或想专心看歌词时一键收起为紧凑横条（记忆用户偏好），兼顾视觉稳定与可读空间。

---

## 4. Core 数据模型与解析规范（`D-player.Core`）

### 4.1 `D-player.Core/Models/LyricsDocument.cs`（`namespace DPlayer.Models`）

```csharp
public enum LyricsKind
{
    None,
    Synced,
    Unsynced,
}

public enum LyricsSource
{
    None,
    SidecarLrc,
    EmbeddedTag,
}

public sealed record LyricLine(
    TimeSpan? Timestamp,
    string PrimaryText,
    string? SecondaryText = null)
{
    public bool HasSecondaryText => !string.IsNullOrEmpty(SecondaryText);
}

public sealed record LyricsDocument(
    LyricsKind Kind,
    LyricsSource Source,
    IReadOnlyList<LyricLine> Lines)
{
    public static LyricsDocument Empty { get; } =
        new(LyricsKind.None, LyricsSource.None, Array.Empty<LyricLine>());

    public bool HasLyrics => Kind != LyricsKind.None && Lines.Count > 0;

    /// <summary>
    /// 返回最后一个 Timestamp &lt;= position 的行索引；
    /// 非同步、空歌词或 position 早于首句时返回 -1。
    /// </summary>
    public int FindActiveLineIndex(TimeSpan position);
}
```

- `FindActiveLineIndex` 采用标准二分查找（前提：`Kind == Synced` 时 `Lines` 已按非递减 `Timestamp` 排序且均非空）。

### 4.2 `D-player.Core/Services/LyricsParser.cs`（`namespace DPlayer.Services`，无 IO 纯函数）

#### 4.2.1 LRC 语法与边界规则（`ParseLrcOrPlainText(string rawText, LyricsSource source)`）
- 空字符串或纯空白直接返回 `LyricsDocument.Empty`。
- 剥离文本开头可能存在的 UTF-8 BOM（`\uFEFF`）。
- 按 `\r\n` / `\n` / `\r` 切分逐行扫描：
  - **`[offset:±N]`**（大小写不敏感，允许冒号两侧空白，单位 ms）：按 LRC 标准符号约定，正值表示歌词**提前**：`effective = max(TimeSpan.Zero, rawTimestamp - TimeSpan.FromMilliseconds(offsetMs))`。若出现多条合法 `[offset:...]`，取最后一条生效，并在生成最终时间轴前统一施加。
  - **行首时间戳**：支持一行前缀挂接 1 个或多个连续时间戳：
    - 格式：`[mm:ss]`、`[mm:ss.f]`、`[mm:ss.ff]`、`[mm:ss.fff]`、`[mm:ss:ff]`、`[mm:ss:fff]`；
    - 分钟允许 `>= 60`（兼容超 1 小时音频），秒严格限定 `00..59`；
    - 小数部分严格缩放：1 位 `×100ms`、2 位 `×10ms`、3 位 `×1ms`。
  - **元数据标签行过滤**：无时间戳且匹配标准元数据键（`ti`、`ar`、`al`、`by`、`re`、`ve`、`length`、`tool`、`id`、`hash`、`sign`、`total`、`offset`，形如 `[key:...]` 且大小写不敏感）的行直接跳过，避免无时间戳回退时把标签头误当歌词显示。
  - **行内逐字时间戳清洗**：使用正则移除增强 LRC 的 `<\d{1,3}:\d{2}(?:[.:]\d{1,3})?>`，再执行 `.Trim()`。
  - **空行丢弃**：清洗后为空或纯空白的条目直接丢弃（避免间奏空时间标签导致高亮停在空白行上）。
  - **稳定排序与同时间戳双语合并**：
    - 按生效 `Timestamp` 升序稳定排序（`OrderBy(e => e.Timestamp)`）。
    - 同一个 `Timestamp` 下的条目合并为 1 条 `LyricLine`：
      - 过滤独立占位符 `"//"`（常见网易云/工具导出的空翻译占位行）；
      - 过滤与同时间戳已收录文本完全相同的重复项（`StringComparison.Ordinal`）；
      - 若过滤后仍有文本：首条为 `PrimaryText`，其余去重文本以 `"\n"` 拼接为 `SecondaryText`。
  - **结果判定**：
    - 若产生 `>= 1` 条同步行 → 返回 `new LyricsDocument(LyricsKind.Synced, source, mergedLines)`。
    - 否则走纯文本回退：跳过元数据标签行与纯空白行，保留所有非空 `.Trim()` 行作为 `LyricLine(null, text)`；若 `>= 1` 条 → 返回 `new LyricsDocument(LyricsKind.Unsynced, source, plainLines)`，否则返回 `LyricsDocument.Empty`。

#### 4.2.2 内嵌 `ATL.LyricsInfo` 转换（`ParseEmbedded(IList<ATL.LyricsInfo>? entries)`）
- 仅考虑 `ContentType is LyricsType.LYRICS or LyricsType.OTHER`（忽略 `CHORD`、`TRIVIA`、`WEBPAGE_URL`、`IMAGE_URL`、`EVENT`、`MOVEMENT_NAME`、`TRANSCRIPTION`）。
- 对每个候选条目：
  1. 若 `SynchronizedLyrics is { Count: > 0 }`：
     - 从 `entry.Metadata` 读取 `"offset"`（若存在且为合法整数，键名大小写不敏感）；
       - **实测确认（`z440.atl.core 8.1.0`）**：将 `[offset:2000]\n[00:10.00]Hello\n[00:15.50]World` 写入 MP3 `USLT` / `LyricsInfo` 并重新读取后，`ATL.Track.Lyrics` 会把 `UnsynchronizedLyrics` 转为 `SynchronizedLyrics`（`Format = LRC`），`Metadata` 原样保留 `offset=2000`，且 **`TimestampStart` 仍为原始 `10000ms` / `15500ms`（ATL 未自动施加 offset）**。因此本解析器必须显式执行 `max(TimeSpan.Zero, rawTimestamp - TimeSpan.FromMilliseconds(offsetMs))`，不会产生双倍偏移。
     - 提取 `TimestampStart >= 0` 的句段（单位 ms），执行相同的行内 `<...>` 清洗、`.Trim()`、空行丢弃、offset 施加、稳定排序与同时间戳双语合并，得到 `Synced` 候选。
  2. 否则若 `!string.IsNullOrWhiteSpace(UnsynchronizedLyrics)`：
     - 直接调用 `ParseLrcOrPlainText(UnsynchronizedLyrics, LyricsSource.EmbeddedTag)`（同时兼容 FLAC `LYRICS`、MP3 `USLT`、M4A `©lyr` 内嵌的 LRC 文本与纯文本）。
- **多条目优选策略**：避免同一首曲目同时存有 `SYLT` 与 `USLT` 时重复展示——按优先级 `(ContentType == LYRICS 优于 OTHER) > (Kind == Synced 优于 Unsynced)` 选取最高优先级中的第一条有效结果（`HasLyrics == true`）。

### 4.3 `ILyricsService` 与 `LyricsService`

- `D-player.Core/Services/ILyricsService.cs`：
  ```csharp
  public interface ILyricsService
  {
      Task<LyricsDocument> LoadAsync(string audioFilePath, CancellationToken ct = default);
  }
  ```
- `D-player.Core/Services/LyricsService.cs`：
  - 注册为 `Singleton`（`ServiceCollectionExtensions.AddDPlayerCore`）。
  - 全程 `Task.Run(..., ct)` 离 UI 线程执行 IO 与 ATL 解析；**永不向调用方抛 IO/解析异常**（取消异常按 `ct.IsCancellationRequested` 正常传播，其它异常记 `Trace.TraceWarning` 并返回 `LyricsDocument.Empty`）。
  - **外部 `.lrc` 读取（优先）**：
    - 候选路径（均严格限定于音频所在目录，防路径穿越，按优先级命中即止）：
      1. 精确同名 `<stem>.lrc`（快路径，无需打开 `ATL.Track`）；
      2. `<Artist> - <Title>.lrc`、`<Artist>-<Title>.lrc`；
      3. `<Title> - <Artist>.lrc`；
      4. `<Title>.lrc`。
      其中第 2～4 级仅打开一次 `ATL.Track`（同步复用其 `Lyrics` 作兜底），并对 Windows 非法文件名字符（`\ / : * ? " < > |`）按「替换为 `_` / 直接剔除 / 替换为全角」三种变体及空白折叠依次尝试。
    - **自定义歌词搜索目录（`AppSettings.LyricsFolders`）**：同目录未命中时，按用户配置的目录顺序依次查找同名 `<stem>.lrc` 与上述元数据候选（经 `LibraryPathNormalizer.NormalizeMany` 规范化去重、跳过不存在或与同目录重复的路径），保存修改后即时调用 `PlayerViewModel.ReloadCurrentLyrics()` 刷新当前曲目歌词；仍未命中则回落音频内嵌标签。
    - 大小保护：超过 `2 * 1024 * 1024` 字节（2 MB）直接跳过并记 `Trace.TraceWarning`，避免异常大文件拖垮内存；
    - 编码探测：复刻 `PlaylistFileEncoding` 的探测链（UTF-8 BOM → UTF-16LE BOM → UTF-16BE BOM → 严格 UTF-8 `throwOnInvalidBytes: true` → GBK 936）；为保持模块边界干净，可在 `LyricsService` 内部封装或把 `PlaylistFileEncoding.Decode` 提升为共享内部 helper（实现时择最简洁无耦合的方式，推荐抽出共享 `TextFileEncoding.Decode` 或直接复用，避免复制代码）。
    - 若 `.lrc` 存在且解析结果 `HasLyrics == true`，直接返回；否则（缺失、空文件、仅元数据、读取失败）继续回落读内嵌标签。
  - **内嵌标签读取（回落）**：`new ATL.Track(audioFilePath).Lyrics` → `LyricsParser.ParseEmbedded(...)`。
  - *Builder call*：本轮不做 `PlaylistFileEncoding` 跨子命名空间改名搬家，直接在 `LyricsService` 内引用 `DPlayer.Services.PlaylistFiles.PlaylistFileEncoding.Decode`（同为 `D-player.Core` 程序集 `internal`，且 `Services -> Services.PlaylistFiles` 属于同层调用，不违反任何 `M3` 分层规则）。若觉得命名误导，也可只做极小注释说明。

---

## 5. ViewModel 与持久化规范（`D-player.Core`）

### 5.1 配置持久化
- `AppSettings` 新增：`public bool TrackInfoCoverCollapsed { get; init; } = false;`
- `appsettings.json` 的 `"Player"` 节新增：`"TrackInfoCoverCollapsed": false`
- `Tests/Services/JsonContractParityTests.cs` 的 `AppSettings_SourceGenMatchesReflection` 补入 `TrackInfoCoverCollapsed = true`，保障 `DPlayerJsonContext` 源生成序列化一致性。

### 5.2 `LyricLineItem`（`D-player.Core/ViewModels/LyricLineItem.cs`）
- `public sealed partial class LyricLineItem : ObservableObject`：
  - `public int Index { get; }`
  - `public TimeSpan? Timestamp { get; }`
  - `public string PrimaryText { get; }`
  - `public string? SecondaryText { get; }`
  - `public bool HasSecondaryText => !string.IsNullOrEmpty(SecondaryText);`
  - `public bool IsSynced => Timestamp.HasValue;`
  - `[ObservableProperty] private bool _isActive;`

### 5.3 `PlayerViewModel.Lyrics.cs`（`partial class PlayerViewModel`）
- 构造函数末尾追加**可选参数** `ILyricsService? lyricsService = null`，对既有 `31` 处测试与冻结 `D-player.WinUI` **100% 源码兼容**。
- 属性：
  - `IReadOnlyList<LyricLineItem> LyricItems`（默认 `Array.Empty<LyricLineItem>()`）
  - `int ActiveLyricIndex`（默认 `-1`）
  - `bool HasLyrics`
  - `bool IsSyncedLyrics`
  - `LyricsSource LyricsSource`
  - `bool IsCoverCollapsed`（在 `Initialize()` 内 `_isInitializing == true` 期间赋初值避免误写盘；`OnIsCoverCollapsedChanged` 触发 `_persistence.UpdateAsync(s => s with { TrackInfoCoverCollapsed = value })`）
- 命令：
  - `[RelayCommand] private void ToggleCoverCollapsed()` → `IsCoverCollapsed = !IsCoverCollapsed;`
  - `[RelayCommand] private void SeekToLyricLine(LyricLineItem? item)` → 若 `IsSyncedLyrics && item?.Timestamp is { } ts`，调用既有 `SeekTo(ts)`。
- 并发与生命周期：
  - 在 `HandleTrackChanged(Track? track)` 中调用 `OnCurrentTrackChangedForLyrics(track)`：
    - 若 `track is null`：取消 `_lyricsLoadCts`，递增 `_lyricsLoadVersion`，清空 `_loadedLyricsTrackPath`，立即重置所有歌词属性为默认值；
    - 若 `string.Equals(track.FilePath, _loadedLyricsTrackPath, StringComparison.OrdinalIgnoreCase)`：跳过重复读盘，仅用当前 `Position` 重算活动行；
    - 否则：取消旧 `_lyricsLoadCts`、递增 `_lyricsLoadVersion`、记录 `_loadedLyricsTrackPath = track.FilePath`、**立即清空上一首 `LyricItems` / `ActiveLyricIndex` / `HasLyrics`**（避免切歌瞬间闪烁旧歌词），捕获 `SynchronizationContext.Current` 并后台启动 `_lyricsService.LoadAsync(track.FilePath, cts.Token)`；
    - 异步返回后封送回捕获的 UI `SynchronizationContext`（若为 null 则直接应用，方便无 SyncContext 单测），二次校验 `!_disposed && version == _lyricsLoadVersion && string.Equals(CurrentTrack?.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase)`，发布新 `LyricItems` / `HasLyrics` / `IsSyncedLyrics` / `LyricsSource` 并立即调用 `UpdateActiveLyricIndex(Position)`（无缝切歌和断点续播启动都能一步定位到正确行）。
  - 在 `PlayerViewModel.cs` 新增 `partial void OnPositionChanged(TimeSpan value)`（调用 `UpdateActiveLyricIndex(value)`）：
    - 快路径：`if (!IsSyncedLyrics || _lyricItems.Count == 0) return;`
    - 二分计算 `next = _currentLyrics.FindActiveLineIndex(value)`；若 `next == ActiveLyricIndex` 直接返回（零分配、零 UI 通知）；
    - 仅翻转旧 `ActiveLyricIndex` 与新 `next` 两行的 `IsActive`，再更新 `ActiveLyricIndex = next`。
  - **注意**：`HandleTrackChanged` 里的事件顺序保持既有约束（`AlbumArtBytes` → `CurrentTrack` → 歌词加载 → `SaveLastPlayedState`），不破坏 Phase 36 终审回归测试。
  - `CleanupAsync()` 取消并释放 `_lyricsLoadCts`。
  - *Builder call*：`TrackInfoView.xaml.cs` 中如未注入 `ILyricsService`（例如 WinUI 或老测试），`PlayerViewModel` 保持 `HasLyrics == false`，绝不抛空引用。

---

## 6. WPF 界面与交互规范

### 6.1 矢量图标（`Themes/Icons.xaml`）
新增两条 24×24 Feather/Lucide 描边几何：
- `Icon.ChevronUp`：`M18,15 L12,9 L6,15`
- `Icon.ChevronDown`：`M6,9 L12,15 L18,9`

### 6.2 `Views/Controls/TrackInfoView.xaml`
**外层两行 + 内层两行嵌套 `Grid`**（保证任何窗口高度下底部 `120px` `SpectrumView` 永不被裁切，与既有行为一致）：
- 外层 `Grid`：`Row 0 (*)`（曲目信息 + 歌词容器）/ `Row 1 (Auto)`（`SpectrumView`，`Height="120"`，保持现状）。
- 内层 `Grid`（位于外层 `Row 0`）：`Row 0a (Auto)`（顶部信息区）/ `Row 0b (*)`（歌词视口）。
  - **矮窗 / 宽栏退化策略**（`MinHeight="500"` 时外层 `Row 0` 仅剩约 `248px`，右栏拖宽时 `Viewbox` 最高 `250px` 会挤占歌词）：展开态 `Header` 的 `ScrollViewer`（`VerticalScrollBarVisibility="Auto"`, `Focusable="False"`）在高度足够时完全无滚动条零变化；当 `Row 0a` 高度受外层 `Row 0` 挤压时（通过 `TrackInfoView.xaml.cs` 在 `SizeChanged` 中动态约束：有歌词时 `ExpandedHeader` 上限取 `availableTop` 或保底允许用户一键点「收起封面」，无歌词时 `ExpandedHeader` 可占用全部 `Row 0` 并内部可滚动），**始终确保底部 `SpectrumView` 完整可见、不溢出底边**。

- **Row 0a (`Auto`) — 顶部信息区**：
  - `CurrentTrack == null`：居中占位 `"播放曲目以查看信息"`（保持现状）。
  - `CurrentTrack != null && !IsCoverCollapsed`（默认展开态）：
    - 保留现有 `Viewbox`（`MaxWidth="250" MaxHeight="250"`、`180×180` 封面）与标题/艺术家/专辑/采样率居中栈；
    - 右上角叠加 `24×24` 轻量折叠按钮 `CollapseCoverButton`（`Focusable="False"`，`Icon.ChevronUp`，`ToolTip="收起封面以展示更多歌词"`，默认 `Opacity="0.55"`、悬停 `1.0`）。
  - `CurrentTrack != null && IsCoverCollapsed`（收起态）：
    - 紧凑横向 `Grid`（`Margin="12,12,12,8"`）：左侧 `40×40` 圆角封面（`CornerRadius="4"`），中间单行标题（`FontSize="13"`, `SemiBold`, `TextTrimming="CharacterEllipsis"`）+ 单行副信息（艺术家与采样率合并显示，缺失字段自动隐藏中间分隔符 `·`），右侧 `24×24` 展开按钮 `ExpandCoverButton`（`Focusable="False"`，`Icon.ChevronDown`，`ToolTip="展开封面"`）。
- **Row 0b (`*`) — 歌词视口**（`Visibility="{Binding HasLyrics, Converter={StaticResource BoolToVisibility}}"`）：
  - 顶部细分割线：`Height="1"`, `BackgroundTertiary`, `Opacity="0.6"`, `Margin="16,10,16,0"`；
  - `ScrollViewer x:Name="LyricsScrollViewer"`（`VerticalScrollBarVisibility="Auto"`, `HorizontalScrollBarVisibility="Disabled"`, `Focusable="False"`, `PanningMode="VerticalOnly"`）；
  - `ItemsControl x:Name="LyricsItemsControl"`（`ItemsSource="{Binding LyricItems}"`, `Focusable="False"`, `IsTabStop="False"`, `Margin="10,24,10,36"`）：
    - 每行容器为透明 `Border`（`CornerRadius="6"`, `Padding="8,5"`, `Margin="0,2"`, `MouseLeftButtonUp="LyricRow_MouseLeftButtonUp"`），内含居中的 `PrimaryText`（`TextWrapping="Wrap"`）与按 `HasSecondaryText` 显示的 `SecondaryText`（`TextWrapping="Wrap"`, `Margin="0,2,0,0"`）。
    - 视觉状态（`Style.Triggers`）：
      - 同步 + 活动行：`PrimaryText` 使用 `AccentPrimary`（`#9E7CFF`）、`FontSize="13.5"`、`FontWeight="SemiBold"`；`SecondaryText` 使用 `ForegroundPrimary`、`Opacity="0.9"`、`FontSize="11.5"`；
      - 同步 + 非活动行：`PrimaryText` 使用 `ForegroundSecondary`、`Opacity="0.72"`、`FontSize="12.5"`；`SecondaryText` 使用 `ForegroundDisabled`、`FontSize="11"`；
      - 同步 + 悬停：`Border.Background` → `#363649`（`SliderTrack` 同色系），`Cursor="Hand"`；
      - 非同步纯文本：`PrimaryText` 使用 `ForegroundPrimary`、`Opacity="0.88"`、`FontSize="12.5"`，`Cursor="Arrow"`，无悬停高亮。
- **外层 Row 1 (`Auto`) — `SpectrumView`**（`Height="120"`，保持现状）。

> *Builder call*：收起态副信息一行可在 `PlayerViewModel.Lyrics.cs` 提供派生只读属性 `CollapsedSubtitleText`（自动拼接非空的 `Artist` 与 `SampleRateText`，避免 XAML 拼出多余 `" · "`）；`PlayerViewModel` 拆分后主文件与 partial 均远小于 `600 LOC`。

### 6.3 `Views/Controls/TrackInfoView.xaml.cs`（平滑滚动与生命周期）
- 正确挂/卸 `DataContextChanged`、`Loaded`、`Unloaded`、`PlayerViewModel.PropertyChanged` 及 `CompositionTarget.Rendering`，确保零事件泄漏。
- **居中目标计算**：对 `LyricsItemsControl.ItemContainerGenerator.ContainerFromIndex(index)` 执行 `TransformToAncestor(LyricsItemsControl)`（或 `ScrollContentPresenter`）获取相对内容顶部的 `lineTop`，计算 `target = Math.Clamp(lineTop + lineHeight / 2 - LyricsScrollViewer.ViewportHeight / 2, 0, LyricsScrollViewer.ScrollableHeight)`。
  - 若 `LyricsScrollViewer.ViewportHeight <= 0` 或容器尚未生成，跳过当次计算，等下一次 `LayoutUpdated` / `SizeChanged` 补齐。
- **动画曲线**：`CompositionTarget.Rendering` 驱动 `220ms` cubic ease-out（`1 - (1 - t)^3`）；新目标到来时以当前 `VerticalOffset` 平滑衔接，到达终点自动摘除 `Rendering` 订阅。
- **手动翻看让位**：监听 `LyricsScrollViewer.PreviewMouseWheel` 及滚动条 `Thumb.DragStarted`（通过 `AddHandler(Thumb.DragStartedEvent, ..., handledEventsToo: true)` 或 `ScrollChanged` 配合标记区分程序滚动与用户滚动），立即取消正在进行的动画并置 `_manualScrollResumeUtc = DateTime.UtcNow + TimeSpan.FromSeconds(4)`。
- **切歌与重排**：
  - `LyricItems` 变更：取消动画、重置 `_manualScrollResumeUtc = DateTime.MinValue`、`ScrollToVerticalOffset(0)`，待 `DispatcherPriority.Loaded` 布局就绪后若 `ActiveLyricIndex >= 0` 则**瞬时**居中（无长距离从头滑滚）。
  - 单击同步歌词行：立即清零 `_manualScrollResumeUtc`（用户主动跳转即刻恢复跟随），再执行 `vm.SeekToLyricLineCommand.Execute(item)`。
  - `LyricsScrollViewer.SizeChanged`（用户折叠/展开封面或调整窗口大小）：若未处于手动翻看暂停期且 `ActiveLyricIndex >= 0`，立即重新居中活动行。
  - 无歌词时：`LyricsScrollViewer` 隐藏，若曾有动画则立即停止。

---

## 7. 耦合与文件预算

- 新增文件：`D-player.Core/Models/LyricsDocument.cs`、`D-player.Core/Services/LyricsParser.cs`、`D-player.Core/Services/ILyricsService.cs`、`D-player.Core/Services/LyricsService.cs`、`D-player.Core/ViewModels/LyricLineItem.cs`、`D-player.Core/ViewModels/PlayerViewModel.Lyrics.cs`（均为小型专注文件，远低于 `600 LOC`）。
- 修改文件：`AppSettings.cs`、`appsettings.json`、`ServiceCollectionExtensions.cs`、`PlayerViewModel.cs`（仅追加可选参数及两处调用点）、`Themes/Icons.xaml`、`Views/Controls/TrackInfoView.xaml(.cs)`。
- 严格 0 diff：`D-player.WinUI/`、`Views/Controls/PlayerBar.xaml.cs`、`Views/Dialogs/SettingsDialog.xaml.cs`、`IPlaybackService.cs`。

---

## 8. 测试与验收计划

1. **单元测试（TDD，Core 纯测）**：
   - `Tests/Models/LyricsDocumentTests.cs`：`Empty` / `HasLyrics` / `FindActiveLineIndex`（首句之前、精确命中、句间、末句之后、非同步、空表）。
   - `Tests/Services/LyricsParserTests.cs`：1/2/3 位小数与冒号毫秒、`>= 60m`、单行多时间戳、正/负 `[offset:]` 与 `0` 钳制、元数据标签行过滤、增强 `<mm:ss.xx>` 清洗、空行丢弃、同时间戳双语合并 + `"//"` 与重复行过滤、纯文本回退、`ParseEmbedded`（`LYRICS` 优于 `OTHER`、`Synced` 优于 `Unsynced`、内嵌 LRC 文本、跳过非歌词 `ContentType`、元数据 `offset`）。
   - `Tests/Services/LyricsServiceTests.cs`：UTF-8 BOM / UTF-16LE / UTF-16BE / 无 BOM UTF-8 / GBK 同目录 `.lrc` 解码、外部优先于内嵌、空或仅元数据 `.lrc` 回退内嵌、超 2 MB 跳过、取消令牌传播、损坏/缺失音频文件绝不抛异常返回 `Empty`（含构造临时 `.lrc` 与真实音频标签读取验证）。
   - `Tests/ViewModels/PlayerViewModelLyricsTests.cs`：异步加载切歌防旧歌词覆盖、同路径不重载、空曲目重置、`OnPositionChanged` 仅翻转新旧两行 `IsActive`、断点续播加载后立即定位、`SeekToLyricLine` 同步跳转/非同步忽略、`IsCoverCollapsed` 初始化不写盘与切换持久化。
   - `Tests/Services/JsonContractParityTests.cs` 与 `JsonSettingsPersistenceTests.cs`：覆盖 `TrackInfoCoverCollapsed` 默认值与源生成往返一致。
2. **门禁与耦合审计**：
   - `powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio` 全绿（Gate 1/3 零警告零错误 + 全量单测 + 9/9 真机音频）。
   - `powershell -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1`：`M2 = 0`、`M3 = 0`、`M4 IPlaybackService = 25`、`M5` 零新增 `> 600 LOC`、`M6 = none`。
   - Release 单文件发布 `0 警告 / 0 错误`。
3. **实机 GUI / UIA 走查**（提前备份并 SHA-256 还原 `%LOCALAPPDATA%\D-player\*.json`，`DPLAYER_SKIP_SHELL_REGISTRATION=1`）：
   - 构造临时测试目录（含双语同步 `.lrc` 曲目、纯文本歌词曲目、无歌词曲目及若工具允许的内嵌歌词样本）；
   - 验证：默认展开态歌词显示与高亮居中、点击折叠按钮收起为 `40px` 单行横条并多出歌词空间、重启后记住折叠态再展开恢复、单击同步行跳转进度、无歌词曲目干净留白、按 `Space` / `←` / `→` 无焦点陷阱。
