# Phase 42 验收记录（常见音频格式扩展与外部 `.cue` 整轨分轨支持 · Core + WPF，2026-12-26）

- **日期**：2026-12-26
- **分支**：`feat/phase42-audio-formats-cue`（隔离 worktree `.worktrees/feat-phase42-audio-formats-cue`，基线 `master` @ `1804493`）
- **范围（Wave 0–3 / Tasks 1–7）**：
  - **依赖归口与格式白名单**：仅在 `D-player.Core/D-player.Core.csproj` 声明 `NAudio.Vorbis 3.0.0`（纯托管 `NVorbis 0.10.5`）与 `Concentus 2.2.3`（纯托管 Opus），零第三方原生 DLL；`AudioConstants` 扩展至 10 种音频后缀（`.mp3` / `.wma` / `.flac` / `.aac` / `.wav` / `.m4a` / `.ogg` / `.opus` / `.aiff` / `.aif`）与 `.cue` 入口支持；`D-player.WinUI/` 严格维持 **0 diff**。
  - **虚拟分轨身份与外部 `.cue` 解析引擎**：新增零 I/O 纯路径协议 `TrackLocator`（`<归一化.cue路径>|<两位轨号>`，以 Windows 禁止的 `|` 分隔避免与 `#` 文件名冲突），以及 `DPlayer.Services.Cue`（`CueModels`、`CueEncodingDetector` BOM/UTF-8/Shift-JIS/GBK 启发式探测、`CueSheetParser` 含 `Path.GetFileName` 同目录沙箱、盘符根目录分隔符保留、同主名唯一音频容错、`MODE1/2352` 忽略、`MM >= 100`、Pre-gap 归前轨与散轨镜像 CUE 判定、`CueSheetCache` 2 MB 限额与双 512 上限 LRU 缓存 + `Exists`/`TrackExists`、`CueDirectoryExpander` 整轨去重与多 CUE 确定性裁决）。
  - **轻量纯托管多格式解码与切片源**：新增 `DPlayer.Services.Audio`（`WaveFileAudioSource`、`AiffAudioSource`、`VorbisAudioSource` 含 NVorbis 0.10.5 250 ms 尾页保护与归零精准重建、`OggContainerReader` RFC 3533 分页/CRC/二分寻址、`OggOpusAudioSource` RFC 7845 48 kHz 浮点直出/`pre_skip`/`output_gain`/80 ms 预热 Seek/末页截断、`SharedAudioSourceHandle` 原子引用计数、`SlicedAudioSource` 75fps 整数帧精准切片与零 Seek 续接、`CompositeAudioSourceFactory` 含 `.ogg` 魔数嗅探自动区分 Opus/Vorbis）。
  - **同物理整轨顺播流接力（路线 1）**：将 `GaplessSlot`、`SlotReplayGainState`、`VersionedReplayGainConfig`、`GaplessReplayGainTracker` 拆至 `GaplessSlot.cs`（`GaplessSampleProvider.cs` 控在 `565 LOC` < 600 红线）；`GaplessSampleProvider` / `GaplessNextTrackPreparer` / `NAudioPlaybackService` 实现同物理整轨相邻分轨零重新开流、零 Seek、0 采样缝隙顺播接力，引入单字 32 位 `_seekOrHandoffState` 位掩码与 peek→seal→verify→`CompareExchange` 协议消除 `TrySeek` 与并发晋升竞态，并在 CUE `Seek` 后自动重装下一曲衔接。
  - **同目录外部封面回退、扫库缓存、歌词与歌单全链路**：新增 `FolderCoverArtResolver`（无内嵌封面时惰性按需读同目录 `<cueStem>` / `cover` / `folder` / `front` / `album` 等 `.jpg`/`.jpeg`/`.png`/`.webp`，单图 ≤ 10 MB）；`AtlMetadataReader` 缓存整轨音频头并兜底 Opus 48 kHz 采样率；`LibraryCacheEntry` 追加向后兼容 `SourceStampTicks` 感知 `.cue` 修改失效；`LyricsService` 支持 CUE 分轨按元数据查找 `.lrc` 并跳过整轨内嵌歌词；`PlaylistTransferCoordinator`、`PlaylistViewModel`、`UpNextPlaybackCoordinator`、`MainViewModel`、`FolderPlaylistSyncCoordinator`、`M3u8Writer`、`PlaylistFileService` 及 WPF `PlaylistView.DragDrop` 全线打通（`PlaylistsSidebarView` 维持仅接 `.m3u`/`.m3u8`/`.pls`）。
  - **ReplayGain 2.0 多格式解码与单遍顺序切段扫描**：新增 `CompositeReplayGainAudioDecoder` 与 `ReplayGainCueBatchAnalyzer`（低优先级 `< 85 KB` 零 LOH 缓冲，同物理整轨单次从帧 0 顺序解码、零 Seek 按帧分流计算单曲与专辑响度，单选中间轨亦顺序跳过前导帧并早停）；`JsonReplayGainCache` 与 `TryGetFileStamp` 支持 `|NN` 键及 `.cue`+音频双戳失效；`ReplayGainTagReader` 对 CUE 路径严格剥离整轨单曲 `REPLAYGAIN_TRACK_GAIN` / `R128_TRACK_GAIN` 标签。
  - **Final Review Fix Wave（基线 `ad0e6bc`）**：`GaplessTrackMetadataHelper.ShouldReplaceTitle` 改用 `TrackLocator.GetDisplayFileName(existing.FilePath)` 并保留空路径守卫，修复 CUE 回退标题（`"Album - Track 01"`）在无缝预装元数据补齐时无法被真实标题替换的问题；`GaplessSampleProvider.TryArmContiguousNext` 与 `NAudioPlaybackService.TryArmContiguousCandidateLocked` 在读取 `expectedHandle.SampleProvider.WaveFormat` 前通过 `TryAcquireRef()` / `ReleaseRef()` 钉住引用，且链仍活跃但句柄过期或装填返回 `false` 时返回 `ContiguousArmResult.FallbackToOpen` 安全回退独立开流；`AtlMetadataReader.TryGetEmbeddedArt` 增加 `try/catch` 防御损坏内嵌封面帧阻断元数据读取或目录封面回退。

---

## 1. 门禁、测试与发布核对

| 项 | 方法 / 命令 | 实测结果（2026-12-26，Final Review Fix Wave） |
|---|---|---|
| 门禁 1（Core+WPF+Tests） | `pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full`（Gate 1） | **0 警告 / 0 错误**（2.45 s） |
| 门禁 2（默认测试） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **927 通过 / 0 失败 / 0 跳过**（4 s 643 ms） |
| 真实音频回归 | `dotnet test D-player.slnf -c Debug -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（12 s 365 ms） |
| 门禁 3（WinUI 编译） | `verify-gates.ps1 -Full`（Gate 3） | **0 警告 / 0 错误**（12.53 s）；`git diff --stat 1804493..HEAD -- D-player.WinUI/` = **0 文件** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true --nologo -v q` | **0 警告 / 0 错误**；产物 `D-player.exe` = **`30,177,148 B`**（较 Phase 41 `29,583,345 B` 仅增 `+593.8 KB`），发布目录 **0 个第三方原生 DLL** |
| 零新抑制 | 全量代码扫描 `#pragma warning disable` / `<NoWarn>` | **0 / 0** |

- 全量测试口径：**936 = 927 默认 + 9 真实音频**。较 Phase 41（`826 = 817 + 9`）净增 **+110 条默认单元测试**（新增 `TrackLocatorAndCueParserTests`、`MultiFormatAudioSourceTests`、`SlicedAudioSourceTests`、`CueContiguousGaplessTests`、`FolderCoverArtResolverTests`、`CueLibraryAndMetadataTests`、`LyricsServiceCueTests`、`CuePlaylistAndPersistenceTests`、`ReplayGainCueAndFormatsTests`）。

---

## 2. 耦合审计核对

脚本：`pwsh -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 41 基线 | Phase 42 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`** |
| `M3 layer violations` | `0 violations` | **`0 violations`** |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 ITrackMetadataReader` | `2 members` | **`2 members`** |
| `M4 ILibraryScannerService / ILibraryCache / IPlaylistService / ISettingsPersistence` | `3 / 2 / 2 / 2` | **`3 / 2 / 2 / 2`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`**（Top 3：`PlayQueueDrawer.xaml.cs` `588`、`ReplayGainScanWorkerPool.cs` `575`、`GaplessSampleProvider.cs` `565`） |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

---

## 3. 已知边界与明确非目标

- 不支持抓轨专用整轨压缩格式（`.ape` / `.wv` / `.tak` / `.tta`）、DSD（`.dsf` / `.dff` / DoP / Native DSD）及 `.m4b` / `.mp4` 视频容器；不支持内嵌在 FLAC `CUESHEET` 元数据块中的内置 CUE（本阶段聚焦外部 `.cue` 文件）。
- 走 Windows Media Foundation 解码的整轨 `.cue`（`.flac` / `.m4a` / `.mp3` / `.wma` / `.aac`）：
  - **顺序连播相邻分轨**：通过同物理整轨顺播流接力实现 **0 采样缝隙**（零重开流、零 Seek）；
  - **ReplayGain 扫描**：通过单遍顺序切段解码实现 **100% 采样级精确**（零 Seek）；
  - **直接点播中间轨或手动拖动进度条**：受 `MediaFoundationReader` 编解码块级定位限制，存在最高约 0–100 ms 的块边界误差（`.wav` / `.aiff` / `.ogg` / `.opus` 则全场景精确到采样帧）。
- 侧边栏 `PlaylistsSidebarView` 拖拽维持仅接收 `.m3u` / `.m3u8` / `.pls` 播放列表文件；`.cue` 入口位于音乐库扫描、文件夹歌单、歌单内容区 `PlaylistView` 拖拽、「添加曲目」与「导入文件夹」。
