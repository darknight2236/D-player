# Phase 42 设计文档：常见音频格式扩展与外部 `.cue` 整轨分轨支持

> 日期：2026-12-26 · 范围：`D-player.Core` + WPF 主壳 + `Tests`（冻结的 `D-player.WinUI/` 严格维持 0 diff）

---

## 1. 意图与背景（Why）

D-player 在前 41 个阶段已具备成熟的本地音频播放与发烧输出能力（WASAPI Shared / Exclusive / ASIO 直通、同规格 Gapless 无缝、ReplayGain 2.0 本地扫描、10 段 EQ、FFT 频谱、多根音乐库与多碟归并、本地双语歌词、队列插队与 Aero × Fluent 双主题视觉系统）。但当前在媒体兼容层仍有两块明显短板：

1. **常见音频格式白名单偏窄**：[AudioConstants.cs](../../../D-player.Core/Models/AudioConstants.cs) 仅放行 `.mp3` / `.wma` / `.flac` / `.aac` / `.wav` 五种后缀，导致本地曲库中非常常见的 `.m4a`（AAC / ALAC 苹果无损）、`.ogg`（Ogg Vorbis）、`.opus`（Ogg Opus）和 `.aiff` / `.aif` 无法被扫描、导入或播放，而项目已引用的 `z440.atl.core 8.1.0` 元数据库和 `NAudio.Core 3.4.0` 其实已具备大半基础能力。
2. **缺少外部 `.cue` 整轨分轨支持**：本地无损专辑收藏中常见「单文件整轨（`.flac` / `.wav` 等）+ 外部 `.cue` 索引表」形态。当前整条链路（扫库、缓存、队列、播放、无缝、ReplayGain、歌词）都默认「一首歌 = 一个独立物理文件」，导致整轨只能作为一整首超长单曲出现，无法按轨浏览、点播、插队、精确测响度或匹配单曲歌词。

本阶段的目标是在不破坏 D-player 「轻量单文件、零原生第三方 DLL、发烧级精准直通」定位的前提下，一次性补齐上述常见音频格式与外部 `.cue` 整轨全链路体验。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）
- **新增 5 个常见音频后缀**：`.m4a`（AAC & ALAC 苹果无损）、`.ogg`（Ogg Vorbis，且按文件头魔数自动兼容 Ogg 封装的 Opus）、`.opus`（Ogg Opus）、`.aiff`、`.aif`；与既有 5 个后缀合并为 10 个支持音频格式。
- **全链路外部 `.cue` 整轨支持**：
  - 音乐库根目录扫描与文件夹绑定歌单自动展开有效整轨 `.cue` 为独立分轨，并自动隐藏被引用的整轨大文件，避免库内重复；
  - 自动识别并跳过 EAC 散轨抓轨顺手生成的「多 `FILE` 散轨镜像 `.cue`」（每个 `FILE` 仅含 1 轨且从 `00:00:00` 起始），不与散轨音频重复、不覆盖原文件内嵌标签；
  - 支持在「添加曲目」弹窗选中 `.cue`、将 `.cue` 直接拖入歌单内容区（`PlaylistView`）、导入文件夹到当前歌单、以及导入/导出含 `.cue` 或虚拟分轨的 `.m3u8` 播放列表；
  - 支持 UTF-8 / UTF-16 BOM / 日文 Shift-JIS (932) / 中文 GBK (936) 多编码自动探测，支持 `FILE` 指向的音频扩展名与实际文件不同（如 `.cue` 写 `.wav` 而磁盘为同名 `.flac`）时的同主文件名容错匹配；
  - 支持精确采样帧切片播放、单轨相对进度条与拖拽、同整轨相邻分轨 0 采样缝隙 Gapless 顺播流接力无缝切换、队列/插队/断点续播持久化恢复、ReplayGain 同整轨单遍顺序切段扫描（单曲与专辑响度均采样级精确）、本地 `.lrc` 歌词按分轨元数据匹配。
- **无内嵌封面时的同目录外部封面回退**：当普通曲目或 `.cue` 分轨对应的音频文件没有内嵌封面时，惰性按需读取同目录常见封面图（如 `cover` / `folder` / `front` / `album` 等 `.jpg`/`.jpeg`/`.png`/`.webp`），统一覆盖音乐库封面网格、专辑详情 Hero 氛围光、右侧 `TrackInfoView` 封面与 Windows SMTC 卡片。
- **依赖归口与架构红线**：新引入的纯托管解码包仅归口在 `D-player.Core.csproj`；保持 `D-player.WinUI/` 严格 0 diff、公共核心接口不膨胀、`M5 Core+WPF (>600 LOC) = 0`、0 警告 0 错误。

### 2.2 非目标（Non-Goals）
- **不做**抓轨专用整轨压缩格式：`.ape`（Monkey's Audio）、`.wv`（WavPack）、`.tak`、`.tta`。
- **不做** DSD（`.dsf` / `.dff` / DoP / Native DSD）以及 `.m4b` / `.mp4` 视频容器。
- **不做**内嵌在 FLAC `CUESHEET` 元数据块中的内置 CUE（本阶段聚焦外部 `.cue` 文件）。
- **不做** `.cue` 写入/编辑功能或向音频文件写回标签/封面。
- **不做** 侧边栏（`PlaylistsSidebarView`）拖拽 `.cue` 自动建歌单（侧栏拖拽保持仅接收 `.m3u/.m3u8/.pls` 播放列表文件；`.cue` 归属曲目入口，在歌单内容区拖入或点击「添加曲目」/「导入文件夹」导入）。
- **不做** MP3/AAC/Vorbis/Opus 有损格式跨不同物理文件的编码器延迟裁剪（沿用 Phase 34 边界）；对 `.flac` / `.m4a` / `.mp3` / `.wma` / `.aac`（走 `MediaFoundationReader` 的格式）整轨 `.cue`，不手写底层 `IMFSourceReader` COM 虚表或新增第三方 FLAC 解码包，**直接双击空降中间轨或手动拖动进度条**允许存在 Media Foundation 编解码块级（最高约 100 ms）落点误差（但顺序连播相邻分轨通过流接力保证 0 采样缝隙，ReplayGain 扫描通过单遍顺序切段保证 0 误差）。
- **不做** WinUI 冻结壳的任何功能变更（维持 0 diff，仅过门禁 3 编译）。

### 2.3 反目标（Anti-Goals）
- 绝不引入几十 MB 的原生 C/C++ DLL（如 FFmpeg）破坏当前轻量单文件发布体验。
- 绝不在播放 `.ogg` 尾页拖动进度条或回跳开头时触发 `NVorbis` 异常导致播放器崩溃或卡死。
- 绝不因为目录里存在损坏的 `.cue` 或指向 `.ape`（不支持格式）的 `.cue` 而隐藏目录中原本合法的音频文件，或拖垮整个库根扫描。
- 绝不把整轨物理音频文件上可能存在的单条 `REPLAYGAIN_TRACK_GAIN` 误用为各首分轨的单曲增益。
- 绝不因为引入虚拟路径字符串而破坏既有用户的 `queue.json`、`library-cache.json`、`replaygain-cache.json`、`settings.json` 向后兼容性。

---

## 3. 架构约束

1. **`D-player.Core` 与 `Tests`**：保持 `net11.0-windows`，100% WPF-free & WinRT-free。
2. **依赖归口**：仅在 `D-player.Core/D-player.Core.csproj` 声明：
   - `NAudio.Vorbis` `3.0.0`（传递引入 `NVorbis 0.10.5`，与既有 `NAudio.Core 3.4.0` 完全兼容，原生实现 NAudio 3 `Span<float>` / `Span<byte>` 签名）
   - `Concentus` `2.2.3`（纯 C# 托管 Opus 解码器，原生支持 `Decode(ReadOnlySpan<byte>, Span<float>, bool)` 浮点直出；不额外引入 `Concentus.Oggfile`）
   - 清理 `D-player.csproj`、`Tests/D-player.Tests.csproj` 与 `D-player.WinUI/D-player.WinUI.csproj` 中手动安装时产生的重复直接引用（通过 `ProjectReference` 自动传递），确保 `git diff -- D-player.WinUI/` 严格为空。
3. **公共核心接口稳定**：`IPlaybackService`（25 成员）、`ITrackMetadataReader`（2 成员）、`ILibraryScannerService`、`ILibraryCache`、`IReplayGainCache`、`IPlaylistService`、`ILyricsService` 保持向后兼容，不打破冻结 WinUI 壳编译和既有 817+9 条测试契约。
4. **代码规模与质量门禁**：
   - `tools/verify-gates.ps1 -Full` 门禁 1/2/3 全部 0 警告 0 错误，禁止 `#pragma warning disable` / `<NoWarn>`；
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1` 维持 `M2 = 0`、`M3 = 0`、`M4` 不退化、`M5 Core+WPF (>600 LOC) = 0`、`M6 = none`；
   - 测试命令遵守 MTP 约束（不传 `--nologo`，使用 `--filter "Category!=AudioDevice"` / `"Category=AudioDevice"`）。

---

## 4. 方案比选（Approaches）

| 维度 | 方案 A（已选定）：轻量纯托管混合管线 + 统一虚拟分轨架构 | 方案 B：FFmpeg 统一解码后端 | 方案 C：严格零新包（仅系统 MF + NAudio） |
|---|---|---|---|
| 解码覆盖 | `.m4a` (AAC/ALAC) 走 MF；`.wav`/`.aiff`/`.aif` 走 NAudio 原生读取器；`.ogg` 走 `NAudio.Vorbis`；`.opus`（含 `.ogg` 封装 Opus）走 `Concentus` + 自研 RFC 7845 Ogg 容器读取器 | FFmpeg `libavformat`/`libavcodec` 统一通吃全部格式 | 仅放开 `.m4a`/`.aiff`，`.ogg`/`.opus` 依赖系统商店可选扩展碰运气 |
| 发布体积与依赖 | 零原生 DLL，单文件发布仅增 < 1 MB；仅增 2 个纯托管 NuGet 包 | 必须捆绑数十 MB 原生 DLL，破坏单文件发布，增加 P/Invoke 与授权复杂度 | 0 新增包 |
| 音质与管线贴合度 | 全链路 32-bit float 直出，保留超 0 dBFS 真峰值精度，支持精准采样级 Seek 与 CUE 切片无缝 | 能力最强但引入大量跨边界桥接与生命周期风险 | 系统 MF 对 Ogg/Opus 兼容性不可控且 Seek 精度差，不满足目标 |
| 结论 | **选定**：最契合 D-player 轻量单文件 + 发烧管线定位，满足本次全部需求 | 过度设计（用户已明确不做 APE/WV/DSD） | 无法稳定支持 `.ogg` / `.opus` |

### 4.1 整轨 `.cue` 与 `MediaFoundationReader` 块级 Seek 精度的取舍（Builder Check 决议）
`NAudio.Wave.MediaFoundationReader` 对 `.flac`（每块 4096–4608 采样，约 93–104 ms）和 `.m4a`（ALAC/AAC）执行 `SetCurrentPosition` 时只能停在编解码帧边界且不裁剪前导样本；若相邻两首整轨分轨各自开流再 Seek，无缝切歌时会出现最高 ~100 ms 的重复音或咔哒声。综合比较三条方案：
- **路线 1（已选定）：同物理整轨顺播流接力 + ReplayGain 同整轨单遍顺序切段扫描**。零新依赖、零自定义 COM 虚表；全格式整轨顺序连播绝对 0 采样缝隙，全格式整轨 ReplayGain 采样级精确且扫描更快；仅对 MF 格式整轨的「直接空降中间轨 / 手动拖动」接受编解码块级（0–100 ms）边界精度。
- **路线 2（放弃）**：自研 `IMFSourceReader` Win32 COM 封装按 `IMFSample` 时间戳裁剪前导帧，或额外引入第三方纯托管 FLAC 解码包。实现与跨系统兼容风险显著高于收益。
- **路线 3（放弃）**：每轨独立开流并放弃 `.flac` 整轨无缝体验。与核心无损整轨听歌场景冲突。

---

## 5. 详细设计

### 5.1 扩展格式白名单与统一虚拟定位器

#### 5.1.1 `AudioConstants`（`D-player.Core/Models/AudioConstants.cs`）
- `AudioExtensions`（10 个实体音频后缀，小写含点）：
  `".mp3", ".wma", ".flac", ".aac", ".wav", ".m4a", ".ogg", ".opus", ".aiff", ".aif"`
- 新增常量与判定：
  - `CueExtension = ".cue"`
  - `IsAudioFile(string? path)`：严格仅匹配上述 10 种音频后缀（不含 `.cue`；若传入 CUE 虚拟定位路径则返回 `false`）。
  - `IsCueFile(string? path)`：匹配 `.cue` 物理文件（不含 `|` 虚拟路径）。
  - `IsSupportedInputFile(string? path)`：`IsAudioFile(path) || IsCueFile(path)`（用于外部文件选择器与歌单拖拽入队）。
  - `FileDialogFilter`：`"Audio & CUE Files|*.mp3;*.wma;*.flac;*.aac;*.wav;*.m4a;*.ogg;*.opus;*.aiff;*.aif;*.cue"`（覆盖「添加曲目」弹窗一次直选音频或 `.cue`）。
- WPF `DragDropExtensions`：
  - 保留 `FilterAudioPaths` 语义或扩展 `PlaylistView.DragDrop.cs` 同时识别 `.cue`（例如新增 `FilterCuePaths` 或 `FilterAudioAndCuePaths`）；当用户将 `.cue` 文件拖入 `PlaylistView` 时，统一转交 `PlaylistTransferCoordinator` 展开分轨入队。`PlaylistsSidebarView` 继续只响应 `FilterPlaylistPaths`（`.m3u` / `.m3u8` / `.pls`）。

#### 5.1.2 `TrackLocator`（新增 `D-player.Core/Models/TrackLocator.cs`）
将全链路分散的 `File.Exists` / `Path.GetFullPath` / `Path.GetDirectoryName` 统一收敛到 `TrackLocator`，作为普通物理文件与 `.cue` 虚拟分轨的唯一身份协议：

- **虚拟分轨路径格式**：`<NormalizedCueFullPath>|<TrackNumber:D2>`
  - 示例：`D:\Music\Album\Album.cue|01`、`D:\Music\Album\Album.cue|12`
  - **分隔符选 `|` 的理由**：Windows 文件系统明令禁止文件名/目录名包含 `|`，与任何真实路径零碰撞、零转义（相比 `#` 不会与 `Song #1.flac` 或 `C#\Album.cue` 冲突）；在 `queue.json`、`library-cache.json`、`replaygain-cache.json`、`settings.json`、`M3u8Writer` 中均为纯字符串，零 Schema 破坏。
- **核心纯函数 API**：
  - `bool IsCueTrack(string? path)` / `bool TryParseCueTrack(string? path, out string cueFilePath, out int trackNumber)`：从末尾查找最后一个 `|`，右侧解析为 `1..99` 整数，左侧非空且以 `.cue` 结尾（`OrdinalIgnoreCase`），且左侧自身不含 `|`。
  - `string FormatCueTrack(string cueFilePath, int trackNumber)`：`Path.GetFullPath(cueFilePath)` + `|` + `trackNumber.ToString("D2", CultureInfo.InvariantCulture)`。
  - `string GetPhysicalPath(string path)`：普通文件返回自身；CUE 轨返回 `cueFilePath`。
  - `string NormalizeKey(string path)`：普通文件返回 `Path.GetFullPath(path)`；CUE 轨返回 `FormatCueTrack(cuePath, trackNumber)`（解析失败或非法字符时安全兜底）。
  - `string NormalizeUpperKey(string path)`：`NormalizeKey(path).ToUpperInvariant()`，供 `JsonReplayGainCache` 和 `PlaybackReplayGainBridge` 使用。
  - `bool TryNormalizeKey(string? path, out string normalized)`：永不抛版本，供 `LibraryGrouping`、`LibraryIndexCoordinator`、`GaplessSampleProvider.PathsEqual` 使用。
  - `string GetDirectory(string path)`：对 `GetPhysicalPath(path)` 取 `Path.GetDirectoryName(Path.GetFullPath(...))`（确保 `Disc 1\Album.cue|01` 仍被 `LibraryIdentity` 正确识别为 `Disc 1` 子目录）。
  - `string GetDisplayFileName(string path)`：普通文件返回 `Path.GetFileNameWithoutExtension(path)`；CUE 轨返回 `"{CueFileNameWithoutExt} - Track {trackNumber:D2}"`（仅作元数据完全缺失时的 fallback 标题与扫描进度展示名）。
  - `bool Exists(string? path)`（由 `TrackLocator` 调用共享只读 `CueSheetCache` 实现，或提供 `TrackExistsChecker` 委托）：
    - 普通文件：`File.Exists(path)`；
    - CUE 轨：要求 `.cue` 文件存在，且解析出的 `CueSheet` 包含该 `trackNumber`，且其解析后的目标整轨音频物理文件真实存在且为支持格式。

---

### 5.2 多格式音频解码管线

将原先硬编码的 `MediaFoundationAudioSourceFactory` 升级为 **`CompositeAudioSourceFactory`**（实现 `IAudioSourceFactory`，注册并供 `NAudioPlaybackService` 与 `CompositeReplayGainAudioDecoder` 复用）。

#### 5.2.1 精确采样定位扩展接口（internal）
为避免整轨 `.cue` 在 WAV / AIFF / Vorbis / Opus 上经 `TimeSpan` 往返产生舍入漂移，新增内部窄接口：
```csharp
internal interface ISampleFrameSeekable
{
    long TotalSampleFrames { get; }
    long PositionSampleFrame { get; set; }
}
```
实现该接口的源（`WaveFileAudioSource`、`AiffAudioSource`、`VorbisAudioSource`、`OggOpusAudioSource`）可直接按精确 `long` 采样帧跳转；未实现该接口的源（`MediaFoundationAudioSource`）通过 `TimeSpan` 定位并在 Seek 后按实际 `CurrentTime` 对齐。

#### 5.2.2 格式分发矩阵

| 后缀 / 探测条件 | 选用解码器 (`IAudioSource`) | 浮点与精度特性 | 容错与说明 |
|---|---|---|---|
| CUE 虚拟路径 (`\|NN`) | `SlicedAudioSource` 包装底层目标音频的 `IAudioSource` | 按 CDDA 75fps 整数帧换算采样窗，零漂移 | 解析 `.cue` 失败或目标文件缺失时抛 `FileNotFoundException` / `InvalidDataException` |
| `.wav` | `WaveFileAudioSource`（封装 `NAudio.Wave.WaveFileReader`） | PCM / IEEE Float 直读，精确 `PositionSampleFrame` 字节定位 | 若遇压缩型/非标准 WAV 无法转 `ISampleProvider`，静默回落 `MediaFoundationAudioSource` |
| `.aiff` / `.aif` | `AiffAudioSource`（封装 `NAudio.Wave.AiffFileReader`） | 无损 PCM 直读，精确 `PositionSampleFrame` 字节定位 | 若遇非标准 AIFF-C 压缩变体，尝试回落 `MediaFoundationAudioSource` |
| `.ogg` | **读取前 64 字节检测首个 OggS 页魔数**：匹配 `OpusHead` → `OggOpusAudioSource`；否则 → `VorbisAudioSource` | 32-bit float 直出，自动兼容把 Opus 存为 `.ogg` 的文件 | 避免扩展名与实际编码不符导致无法播放 |
| `.opus` | `OggOpusAudioSource`（自研 RFC 3533/7845 + `Concentus 2.2.3`） | 48 kHz 32-bit float 直出，保留超 0 dBFS 真峰值 | 详见 §5.2.4 |
| `.mp3` / `.wma` / `.flac` / `.aac` / `.m4a` | `MediaFoundationAudioSource`（`MediaFoundationReader`） | `.m4a` 同时覆盖 AAC 与 Windows 10/11 原生 ALAC 无损；离线 ReplayGain 请求 `RequestFloatOutput = true` | 保持既有稳定路径 |

#### 5.2.3 `VorbisAudioSource`（封装 `NAudio.Vorbis.VorbisWaveReader`）
- 直接使用 `NAudio.Vorbis 3.0.0` 的 `VorbisWaveReader`（其 `Read(Span<byte>)` / `ToSampleProvider().Read(Span<float>)` 已原生对齐 NAudio 3）。
- **必须包含针对 `NVorbis 0.10.5` 已知 Seek 限制的两项防御**：
  1. **尾页 Seek 保护**：定义安全尾距 `TailGuardFrames = SampleRate / 4`（250 ms）。若目标帧落入 `[TotalFrames - TailGuardFrames, TotalFrames]` 或 `NVorbis` 在 Seek 时抛出异常（`ArgumentOutOfRangeException` / `InvalidOperationException` / `EndOfStreamException`），安全置位 `_forcedEof = true`（不抛异常；随后 `Read` 返回 `0` 触发自然切歌/播完，`CurrentTime` 返回 `TotalTime`）。若目标超出尾距但 Seek 仍异常，则回退尝试更早安全位置或置 `_forcedEof`。
  2. **归零 Seek 精准重置**：当目标位置 `<= 0` 时，清除 `_forcedEof` 并尝试 `reader.SamplePosition = 0`；若重置后 `reader.SamplePosition > 0`（已知 NVorbis 0.10.5 偶发归零不准缺陷），则**原位关闭并重建底层 `VorbisWaveReader`**，保证单曲循环和 CUE Track 01 严格从第 0 采样起播。

#### 5.2.4 `OggOpusAudioSource` 与 `OggContainerReader`（RFC 3533 + RFC 7845 + `Concentus 2.2.3`）
拆分为两个职责单一、均严格 `< 350` LOC 的 `internal` 类，放于 `D-player.Core/Services/Audio/`：

1. **`OggContainerReader`**（纯 C# RFC 3533 Ogg 逻辑流分页与拆包器）：
   - 打开只读可 Seek 的 `FileStream`；
   - 解析 `OggS` 页头（版本 0、flags、`granule_position`、`bitstream_serial_number`、`page_sequence_number`、lacing table）；只跟踪首个逻辑流 `serial`（忽略未知/并发非音频流）；
   - 按 lacing 规则（`255` 续接、`< 255` 终结）拼装完整跨页 packet，记录每个结束页对应的 `granule_position`；
   - 初始化时从文件末尾向前扫描（最多 65,307 字节即 RFC 3533 最大单页长度窗口，必要时逐块扩大）找到同 `serial` 最后一个合法 Ogg 页，读取 `FinalGranulePosition`；
   - 提供 `SeekToGranule(long targetGranule)`：在 `[firstAudioPageOffset, fileLength]` 区间基于页起始偏移与页 `granule_position` 做二分查找，定位到**最后一个 `pageGranule <= targetGranule`** 的音频页边界（若找不到则回到首音频页），清空残留 packet 状态。

2. **`OggOpusAudioSource`**（实现 `IAudioSource`、`ISampleProvider`、`ISampleFrameSeekable`）：
   - 验证第 1 包 `OpusHead`（长度 ≥ 19，魔数 `"OpusHead"`，`version` 高 4 位必须为 0，`channels >= 1`，解析小端 `pre_skip`、`output_gain` Q7.8、以及 `channel_mapping_family`）；
   - 跳过第 2 包 `OpusTags`（校验 `"OpusTags"` 魔数）；
   - 创建 Concentus 解码器：
     - `mappingFamily == 0` 且 `channels is 1 or 2`：`OpusCodecFactory.CreateDecoder(48000, channels)`（`IOpusDecoder`）；
     - `mappingFamily == 1` 且 `channels is >= 3 and <= 8`：校验 `OpusHead` 长度 ≥ `21 + channels`，读取 `streamCount`、`coupledCount`、`channelMapping[]`，使用 `OpusCodecFactory.CreateMultistreamDecoder(48000, channels, streamCount, coupledCount, channelMapping)`（若不支持该族则抛 `NotSupportedException`）；
   - `WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, channels)`；
   - **增益处理**：按 RFC 7845 §5.1 计算 `outputGainLinear = outputGainQ78 == 0 ? 1.0f : MathF.Pow(10f, outputGainQ78 / 5120f)`；每个解码帧输出后若 `outputGainLinear != 1.0f` 乘以该增益（`R128_TRACK_GAIN` / `R128_ALBUM_GAIN` 规范定义为叠加在 `output_gain` 之后的增量，因此与 Phase 39 `ReplayGainTagReader` 完全正交无重复）；
   - **首尾精确裁剪**：
     - 起始有效 granule 基准：`startGranule = preSkip`（若流首音频页带有非零起始偏置，取 `preSkip` 为标准文件基准）；
     - `TotalSampleFrames = Math.Max(0L, finalGranule - preSkip)`；
     - 解码读取时：开播或 Seek 后丢弃 `skipFramesRemaining` 帧；当某页为含 `end-of-stream` 或当前输出帧将超过 `TotalSampleFrames` 时，严格截断到 `TotalSampleFrames`，绝不吐出尾部编码填充静音；
   - **精确 Seek（带 RFC 7845 80 ms 预热）**：
     - 设目标输出帧 `targetFrame` 钳制于 `[0, TotalSampleFrames]`；
     - `targetGranule = targetFrame + preSkip`；
     - `prerollGranule = Math.Max(0L, targetGranule - 3840L)`（48000 × 0.08 s = 3840 帧）；
     - `decoder.ResetState()` → `oggReader.SeekToGranule(prerollGranule)` → 连续解码至落入目标包，精确计算需丢弃的前置帧数，将超出 `targetFrame` 的剩余帧保留在 `_pendingBuffer` 中供下次 `Read` 无缝吐出。

#### 5.2.5 `SlicedAudioSource` 与同整轨顺播流接力（外部 `.cue` 精准切片与 0 缝无缝）
位于 `D-player.Core/Services/Audio/SlicedAudioSource.cs`，实现 `IAudioSource` + 内部 `SlicedSampleProvider`；同时为确保 `GaplessSampleProvider.cs`（当前 563 LOC）在接入流接力后依然严格低于 600 LOC（CouplingAudit `M5 = 0`），将 `GaplessSlot`、`SlotReplayGainState`、`VersionedReplayGainConfig` 与共享底层源引用计数组件 `SharedAudioSourceHandle` 独立拆至 `D-player.Core/Services/GaplessSlot.cs`。

- **精确采样窗计算**：
  - 接收 `IAudioSource inner`、`string physicalAudioPath`、`long startCueFrames`（1/75 秒 CDDA 帧整数）、`long? endCueFrames`（非末轨为下一同文件音轨的 `INDEX 01` 帧数；末轨为 `null`）。
  - 换算规则：`sampleRate = inner.WaveFormat.SampleRate`、`channels = inner.WaveFormat.Channels`：
    - `startFrame = (startCueFrames * sampleRate) / 75L`（对 44100 / 48000 / 88200 / 96000 / 192000 Hz 均为精确整数除法，**零舍入误差**；对非 75 倍数采样率用 `Math.Round(startCueFrames * sampleRate / 75.0)` 兜底）；
    - 若 `endCueFrames.HasValue`：`endFrame = (endCueFrames.Value * sampleRate) / 75L`（并钳制 `>= startFrame`）；
    - 若 `endCueFrames is null`：按 `inner` 总时长推导 `TotalTime = Max(Zero, inner.TotalTime - startTime)`，读取直至 `inner` 返回 `0`；
    - 对有 `endFrame` 的轨道：`sliceFrames = endFrame - startFrame`，`TotalTime = TimeSpan.FromSeconds(sliceFrames / (double)sampleRate)`（若 `inner.TotalTime > Zero` 且 `startTime + TotalTime > inner.TotalTime`，按实际文件尾安全钳制，防止不规范 `.cue` 时间超出音频总长导致播完判定异常）。
- **初始化定位与 Seek**：
  - 首次打开单轨且 `startFrame > 0` 时：若 `inner is ISampleFrameSeekable seekable`，直接 `seekable.PositionSampleFrame = startFrame`（`.wav`/`.aiff`/`.ogg`/`.opus` 采样级精准）；否则设置 `inner.CurrentTime = TimeSpan.FromSeconds(startFrame / (double)sampleRate)`（`.flac`/`.m4a`/`.mp3` 等 MF 格式受块级边界精度限制）。
  - 维护本地 `_relativeFramesRead`（以采样帧计）：
    - `CurrentTime` getter：返回 `TimeSpan.FromSeconds(Math.Min(_relativeFramesRead, sliceFrames) / (double)sampleRate)`（单调精确，不抖动）；
    - `CurrentTime` setter：钳制目标到 `[0, TotalTime]`，计算 `targetRelFrame` 和 `targetAbsFrame = startFrame + targetRelFrame`；若 `inner is ISampleFrameSeekable` 精确设置 `PositionSampleFrame = targetAbsFrame` 且 `_relativeFramesRead = targetRelFrame`；否则设置 `inner.CurrentTime = absTime`，并以 `Clamp(inner.CurrentTime - startTime, 0, TotalTime)` 同步 `_relativeFramesRead`。
- **同物理整轨顺播流接力（Same-File Contiguous Handoff，路线 1 核心）**：
  - `SlicedAudioSource` 暴露只读切片元数据 `CueSliceMetadata(string PhysicalAudioPath, long StartFrame, long? EndFrame)`，并支持通过 `SharedAudioSourceHandle`（原子引用计数包装底层 `IAudioSource` + 共享 `ISampleProvider`）构造**接力子视图 `CreateContiguousContinuation(long nextStartFrame, long? nextEndFrame)`**——新视图**共享同一底层流实例、不重新打开文件、不做任何 Seek**，其起始位置天然承接当前解码流刚好停住的分界采样点！
  - **预装判定（`GaplessNextTrackPreparer` + `GaplessSampleProvider`）**：
    - 当预装下一轨 `nextTrack` 时，若当前活跃槽位的源是 `SlicedAudioSource`（记为 `activeSlice`），且 `nextTrack` 也是 CUE 虚拟分轨，满足：
      1. `string.Equals(nextAudioPath, activeSlice.PhysicalAudioPath, StringComparison.OrdinalIgnoreCase)`；
      2. `activeSlice.EndFrame.HasValue && nextStartFrame == activeSlice.EndFrame.Value`（首尾严格相接，如 Track N → Track N+1）。
    - 则不通过 `_sourceFactory.Create` 新开解码器，而是调用 `GaplessSampleProvider.TryArmContiguousNext(...)` 登记一个零开流接力槽位（记录期望接力的源引用、`nextTrack`、下一轨 `[nextStartFrame, nextEndFrame]`、`version` 与 `SlotReplayGainState`）。
  - **音频线程切槽交接（零锁、0 采样缝隙）**：
    - `SlicedSampleProvider.Read(Span<float> buffer)` 读到 `remainingFrames <= 0`（精确停在 `EndFrame`）时返回 `0`，绝不多消费下一轨的哪怕 1 个采样；
    - `GaplessSampleProvider.Read` 收到 `0` 后原子摘下 `_nextSlot`：
      - 若是同源接力槽位且底层 `SharedAudioSourceHandle` 与当前活跃槽位一致：直接通过 `activeSlice.CreateContiguousContinuation(nextStartFrame, nextEndFrame)` 构造共享底层流的新 `SlicedAudioSource`（递增底层引用计数，不关闭流、不 Seek），交接为新 `_activeSlot`；随后与常规切槽完全一致地重置 ReplayGain 槽位增益（第 0 采样生效）、更新 `_lastKnownTrack`、按原 FIFO 顺序回调 `_onTransitioned` / `_onSlotTransitioned`（触发 UI 切曲、进度归零、自动预装 Track N+2），并在线程池递减旧槽位 pin（因新槽位持有底层引用计数，底层解码流继续平稳存活，直到最后一个接力槽位退出或拆链时释放）；
      - 若用户在中途 Seek、单曲循环、或跳播不相邻曲目（如 Track 02 → Track 07），则不满足接力条件，自动走普通独立 `SlicedAudioSource` 预装；极端并发竞态下若接力源句柄不再匹配当前活跃源，则放弃接力避免串音。
  - **结果**：无论是 `.flac`、`.m4a`、`.mp3` 还是 `.wav`/`.aiff`/`.ogg`/`.opus`，整轨专辑从头顺序连播时 **Track N 最后一帧与 Track N+1 第一帧逐比特严丝合缝，EQ、频谱、WASAPI 独占 / ASIO 时钟与 ReplayGain 槽位切换全程零中断**。

---

### 5.3 外部 `.cue` 解析、编码探测、容错与缓存

新增 `D-player.Core/Services/Cue/` 目录，职责清晰拆分：

#### 5.3.1 数据模型（`CueModels.cs`）
- `CueSheet`：
  - `string CueFilePath`（归一化绝对路径）
  - `long CueLastWriteTimeUtcTicks`、`long CueFileSizeBytes`
  - `string? AlbumTitle`、`string? AlbumPerformer`、`string? Genre`、`int? Year`、`int? DiscNumber`
  - `IReadOnlyList<CueFileSection> FileSections`
  - `IReadOnlyList<CueTrackEntry> Tracks`（已解析有效音频轨道）
  - `bool IsMultiFileMirrorCue`（判定是否为散轨镜像 CUE）
  - `IReadOnlySet<string> CoveredAudioPaths`（所有被有效整轨分轨引用的归一化物理音频路径集合）
- `CueTrackEntry`：
  - `int TrackNumber`（`1..99`）
  - `string VirtualPath`（`TrackLocator.FormatCueTrack(cueFilePath, trackNumber)`）
  - `string AudioFilePath`（归一化后的真实物理音频路径）
  - `string Title`、`string? Artist`、`string? Album`、`string? Genre`、`int? Year`、`int? DiscNumber`
  - `long StartCueFrames`（`INDEX 01` 的 1/75s 帧数；若无 `INDEX 01` 则回落 `INDEX 00`）
  - `long? EndCueFrames`（同 `FILE` 下一 `AUDIO` 轨的 `INDEX 01` 帧数；末轨为 `null`）
  - `TimeSpan StartTime`、`TimeSpan? EndTime`

#### 5.3.2 编码探测（`CueEncodingDetector.cs`）
静态构造注册 `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)`，解码顺序：
1. **BOM 优先**：UTF-8 BOM / UTF-16 LE BOM / UTF-16 BE BOM 直接解码。
2. **严格 UTF-8**：用 `new UTF8Encoding(false, throwOnInvalidBytes: true)` 尝试解码，成功即返回 UTF-8（覆盖所有现代 UTF-8 无 BOM `.cue`）。
3. **Shift-JIS (932) vs GBK (936) 启发式判别**：
   - 分别用带 `DecoderFallback.ExceptionFallback` 的 `932` 与 `936` 尝试解码；
   - 仅一方成功（零非法字节序列）→ 直接采用该方；
   - 双方皆成功 → 对两份解码文本计算语言特征分：
     - 统计日文平假名（`U+3040..U+309F`）、全角片假名（`U+30A0..U+30FF`）、日文长音符 `ー`（`U+30FC`）及常见日文全角符号命中率（正分）；
     - 对半角片假名簇（`U+FF61..U+FF9F`）与控制/私用区字符扣分（中文 GBK 被误按 Shift-JIS 解码时极易产生大段孤立半角片假名）；
     - 统计常用简化汉字 / 常见中文标点得分；
     - 只有在 Shift-JIS 得分显著高于 GBK（尤其是命中真实日文假名特征）时选择 Shift-JIS，否则默认回落 GBK（与既有 `PlaylistFileEncoding` 中文环境默认一致）。
4. 兜底：若两者均含非法字节，退回带替换符的 GBK 解码，绝不抛异常。

#### 5.3.3 语法解析、目标音频匹配与散轨防重（`CueSheetParser.cs`）
- **文件大小保护**：外部 `.cue` 上限 `2 MB`（超过视为非正常文本文件静默忽略）。
- **语法支持**：
  - 顶层：`TITLE`、`PERFORMER`、`REM GENRE`、`REM DATE`（从字符串中提取首个 4 位有效年份 `1900..2999`）、`REM DISCNUMBER`（提取正整数碟号）；
  - `FILE <path> <type>`：支持双引号包裹与无引号写法；忽略行尾空白和 `BINARY`/`WAVE`/`MP3`/`AIFF` 等类型词；
  - `TRACK <nn> <mode>`：仅保留 `mode == "AUDIO"`（忽略 `MODE1/2352` 等数据轨），`nn` 须在 `1..99`；
  - 轨内：`TITLE`、`PERFORMER`（缺省继承顶层 `AlbumPerformer`）、`REM GENRE`（缺省继承顶层）、`REM DATE`（缺省继承顶层）；
  - `INDEX <ii> <MM>:<SS>:<FF>`：解析 `MM`（允许 `>= 100`）、`SS`（`0..59`）、`FF`（`0..74`），换算 `frames = (MM * 60L + SS) * 75L + FF`。每轨以 `INDEX 01` 为起播点（若缺 `INDEX 01` 且存在 `INDEX 00` 则回落 `INDEX 00`）；
  - **Pre-gap（`INDEX 00`）规则**：采用与 foobar2000 及物理 CD 一致的「Append gap to previous track」规则——第 `i` 轨 `EndCueFrames = 第 i+1 轨 StartCueFrames (INDEX 01)`，末轨 `EndCueFrames = null`。保证整张专辑无缝连播不丢任何曲间过渡/掌声，同时单播任一曲时从正歌精确起播。
- **目标音频文件解析与同主文件名容错**：
  - 取 `FILE` 指令的文件名（仅 `Path.GetFileName` 防止恶意绝对/穿越路径，优先在 `.cue` 同目录查找）：
    1. 若 `Path.Combine(cueDir, fileName)` 存在且 `AudioConstants.IsAudioFile` 为真 → 直接命中；
    2. 否则，提取 `stem = Path.GetFileNameWithoutExtension(fileName)`，在 `cueDir` 中查找**同主文件名（大小写不敏感）且属于 `AudioConstants.IsAudioFile` 的文件**：若恰好找到 **1 个**（如 `.cue` 写 `Album.wav`，实际磁盘上是 `Album.flac`）→ 自动命中；若为 0 个或多个有歧义 → 该 `FILE` 块视为无法解析。
- **散轨镜像 CUE（Multi-file CUE）判定**：
  - 若一份 `.cue` 满足：每个有效 `FILE` 块下**仅有 1 首 `AUDIO` 轨**且该轨 `StartCueFrames == 0` → 标记 `IsMultiFileMirrorCue = true`，且 `CoveredAudioPaths` 为空集。
  - **分场景行为**：
    - **音乐库扫描 & 文件夹绑定歌单**：遇到 `IsMultiFileMirrorCue == true` 直接跳过，保留原始散轨音频文件及其完整内嵌标签，绝不重复、绝不降级标签。
    - **用户手动选入/拖入歌单**（「添加曲目」/ 拖入 `PlaylistView` / `.m3u8` 导入 `.cue`）：遇到 `IsMultiFileMirrorCue == true` 时，自动把其中每个 `FILE` 对应的真实物理音频路径按轨序展开加入歌单（而不是生成冗余 `|NN` 虚拟路径）。
- **整轨 `FILE` 覆盖去重**：
  - 仅当某 `FILE` 块含 `>= 2` 首有效轨（或单轨且 `StartCueFrames > 0`），且解析出的音频文件真实存在并受支持时，将该物理音频路径加入 `CoveredAudioPaths`；
  - 若目录下存在多个 `.cue` 指向同一整轨音频文件，按 `.cue` 归一化路径字典序（`OrdinalIgnoreCase`）首个有效整轨 `.cue` 生效，其余冲突 `.cue` 对同一整轨不重复展开，防止整张专辑翻倍。

#### 5.3.4 轻量缓存（`CueSheetCache.cs`）
- 进程内有界线程安全缓存（按 `Normalize(cuePath)` 为键，记录 `(FileLength, LastWriteTimeUtcTicks, CueSheet)`；上限如 512 份，超限清最旧）。
- 同时缓存对应物理音频的轻量头信息 `AudioFileHeaderInfo(TimeSpan Duration, int? SampleRate)`（按 `(audioPath, length, mtime)` 缓存），确保读取一张 15 轨整轨 `.cue` 的全部元数据时只解析 **1 次 `.cue` + 1 次物理音频头信息**！

---

### 5.4 同目录外部封面回退（`FolderCoverArtResolver`）

新增 `D-player.Core/Services/FolderCoverArtResolver.cs`：
- **调用点**：仅在 `AtlMetadataReader.ReadCoreAsync(..., includeAlbumArt: true)`（包含 CUE 轨元数据读取）且**音频内嵌封面为空**时执行；`ReadMetadataOnlyAsync`（扫库与缓存水化）绝不触发封面磁盘读。
- **查找规则**：
  - 只查找目标目录（普通曲目为音频所在目录；CUE 轨优先整轨音频目录，通常与 `.cue` 同目录）；
  - 候选主文件名优先级（大小写不敏感）：
    - 若是 CUE 轨，先查 `<CueFileStem>`（如 `Album.jpg`）；
    - 通用标准封面名：`cover`、`folder`、`front`、`album`、`albumart`、`albumartsmall`；
  - 候选扩展名优先级：`.jpg`、`.jpeg`、`.png`、`.webp`；
  - 单文件大小上限 **10 MB**（`> 10 * 1024 * 1024` 跳过），读取异常静默返回 `null`。
- **受益链路**：`LibraryCoverLoader`（库网格与详情页）、`PlaylistTransferCoordinator.EnsureAlbumArtAsync`（断点续播与队列）、`PlayerViewModel`（右侧 `TrackInfoView` 封面 + Phase 41 专辑氛围光采样 + Phase 36 Windows SMTC 封面流）全部自动共享，无需改动任何 UI 控件。

---

### 5.5 全链路集成点设计

#### 5.5.1 元数据读取（`AtlMetadataReader`）
- 入口先判 `TrackLocator.TryParseCueTrack(filePath, out var cuePath, out var trackNumber)`：
  - **普通物理文件**：保持现有 `new ATL.Track(filePath)` 逻辑，并在 `includeAlbumArt && albumArt is null` 时回退调用 `FolderCoverArtResolver.TryLoad(filePath)`。
  - **额外注意 Opus 采样率与时长**：验证 `ATL.Track` 对 `.m4a` / `.ogg` / `.opus` / `.aiff` 的 `DurationMs` 与 `SampleRate`；对 `.opus`，`ATL.Track.SampleRate` 若返回原始采样率或 0，必要时统一以 RFC 7845 解码采样率 48000 Hz 兜底（且播放建链后 `GaplessSlot` 也会用真实 `source.WaveFormat.SampleRate` 和 `source.TotalTime` 刷新）。
  - **CUE 虚拟分轨**：
    1. 从 `CueSheetCache` 解析 `CueSheet` 并定位 `CueTrackEntry`；若找不到则返回 `CreateFallback(filePath)`。
    2. 读取（或命中缓存）底层物理音频的 `Duration` 与 `SampleRate`；计算该轨精确时长：`entry.EndTime.HasValue ? Clamp(entry.EndTime - entry.StartTime) : Max(Zero, audioDuration - entry.StartTime)`。
    3. 标题、艺术家、专辑、流派、年份、曲号、碟号以 `.cue` 轨信息为主；若 `.cue` 缺失专辑/艺术家/年份/流派/碟号，回落补充物理音频文件的对应标签（如整轨 FLAC 写的 `DISCNUMBER` 或 `DATE`）。
    4. 若 `includeAlbumArt == true`：先查物理整轨音频的内嵌封面（`ATL.Track(entry.AudioFilePath).EmbeddedPictures`），为空时再调用 `FolderCoverArtResolver.TryLoad(entry.AudioFilePath, cuePath)`。

#### 5.5.2 音乐库扫描、缓存与实时监听
- **`LibraryScannerService.ScanFolderWithStatus`**：
  - 遍历目录收集全部 `IsAudioFile` 文件和 `IsCueFile` 文件；
  - 按目录/字典序解析 `.cue` 文件，识别有效整轨 `.cue` 与 `coveredAudioFiles`；
  - 返回 `ScanAvailable(items)`，其中 `items` = `(未覆盖的物理音频文件) ∪ (有效整轨 CUE 的所有虚拟分轨路径)`。
- **`LibraryCacheEntry`（`D-player.Core/Models/LibraryCacheEntry.cs`）**：
  - 末尾追加可选属性 `long? SourceStampTicks = null`（默认 `null`，旧 JSON 缓存零破坏）。
  - 普通音频文件保持 `null`（维持现有增量 diff 策略）；CUE 虚拟条目记录 `.cue` 文件的 `LastWriteTimeUtc.Ticks`。
- **`LibraryScannerService.ComputeDiff`**：
  - 键归一化改用 `TrackLocator.NormalizeKey`；
  - 对命中的 CUE 虚拟条目额外校验 `entry.SourceStampTicks == currentCueMtimeTicks`：一旦用户编辑保存了 `.cue` 修正歌名或时间戳，下次刷新/重扫立刻自动标为需重读，绝不滞留陈旧缓存！
- **`LibraryRootScanner` / `LibraryIndexCoordinator` / `LibraryGrouping` / `LibraryIdentity` / `FolderPlaylistSyncCoordinator`**：
  - 全部把直接 `Path.GetFullPath(track.FilePath)` / `Path.GetDirectoryName(Path.GetFullPath(...))` 替换为 `TrackLocator.NormalizeKey` / `TrackLocator.GetDirectory`。
  - **多碟 CUE 自动兼容**：若多碟整轨放在 `Disc 1/Album.cue` + `Disc 2/Album.cue`，或在 `.cue` 中写了 `REM DISCNUMBER 1` / `Album [Disc 1]`，`LibraryIdentity` 自动无缝归并为同一张多碟专辑并在详情页分 `Disc 1 / Disc 2` 展示。
- **`FileSystemLibraryWatcher`**：
  - 现有 `Filter = "*"` 已能监听 `.m4a` / `.ogg` / `.opus` / `.aiff` / `.cue` 的增删与重命名，无需改动过滤逻辑。

#### 5.5.3 歌单、队列、临时插队与断点续播
- **`PlaylistTransferCoordinator`**：
  - `AddToQueueAsync`：打开 `AudioConstants.FileDialogFilter`（含 `.cue`）；若选中项为 `.cue` 文件，按 §5.3.3 展开为分轨（整轨 `.cue` → 虚拟分轨列表；散轨镜像 `.cue` → 物理音频列表）批量读取元数据并加入队列。
  - `ImportFolderToCurrentAsync`：改为复用 `LibraryScannerService` 的整轨 `.cue` 去重展开规则，避免手动导入文件夹到当前歌单时既加入整轨大文件又漏掉分轨。
  - `DropExternalFilesAsync`：同样支持混合传入音频路径与 `.cue` 路径，`.cue` 自动展开。
- **持久化恢复存在性校验**：
  - `PlaylistViewModel` 构造过滤、`PlaylistQueueEditor.MapCurrentIndexAfterFilter`、`UpNextPlaybackCoordinator.HydrateUpNext`、`MainViewModel.RestoreLastPlayedAsync` 四处将 `File.Exists(path)` 升级为 `TrackLocator.Exists(path)`。
  - 重启后：普通歌单、文件夹歌单、隐藏库队列、临时插队 `UpNext` 和断点续播 `LastPlayedPath` 均能完整恢复 `.cue` 分轨与新格式曲目！
- **`.m3u8` 播放列表导入与导出**：
  - `M3u8Writer`：写出 `track.FilePath`（含 `<cuePath>|NN`）与正确显示名（`TrackLocator.GetDisplayFileName` 兜底）。
  - `PlaylistFileService.Classify`：
    - 识别 `TrackLocator.TryParseCueTrack(entry, ...)` → 归一化后通过 `TrackLocator.Exists` 校验，有效则收入 `AcceptedPaths`，实现导出再导入 100% 往返；
    - 识别 `.cue` 物理路径（支持相对路径）→ 文件存在时展开有效分轨收入 `AcceptedPaths`（若整份 `.cue` 损坏/无有效音频则记为 `SkippedUnsupported`）；
    - 普通音频文件按 10 种后缀白名单 + `File.Exists` 处理。

#### 5.5.4 ReplayGain 2.0 响度均衡与离线扫描
- **离线解码器升级与单遍顺序切段扫描（路线 1 核心）**：
  - `MediaFoundationReplayGainDecoder` 升级为 **`CompositeReplayGainAudioDecoder`**，统一支持 `.m4a` / `.ogg` / `.opus` / `.aiff` / `.aif` 与 CUE 虚拟分轨（全格式 32-bit float 直出，保持低优先级与 `< 85 KB` LOH 零分配缓冲）。
  - **CUE 同整轨单遍顺序切段扫描（`ReplayGainCueBatchAnalyzer`）**：
    - `ReplayGainScanWorkerPool` 展开每个 `ReplayGainScanGroup` 时，对仍需实际解码（未命中缓存/标签）的 CUE 虚拟分轨按底层物理音频路径分组并按 `StartCueFrames` 升序排列：
      - 若同物理文件存在多首待扫描 CUE 轨（如整张专辑扫描），合并为一个单遍顺序任务：**只打开 1 次物理整轨音频文件，从第 0 帧顺序解码直至最高分轨终点（不做任何 Seek！）**，按当前累计解码采样帧 `currentFrame` 将各区间 `[startFrame, endFrame)` 精确分流至每首轨独立的 `EbuR128Analyzer`（超界截断、末轨直读到 EOF），扫描完毕逐轨回写缓存并归并进 `AlbumBatch` 计算精准 `AlbumGain` / `AlbumPeak`；
      - 若仅扫描单首非 Track 01 的 CUE 轨：底层为 `ISampleFrameSeekable`（`.wav`/`.aiff`/`.ogg`/`.opus`）直接精确帧 Seek 后扫描区间；底层为 MF 格式（`.flac`/`.m4a`/`.mp3`）同样走顺序流跳过前导帧（`currentFrame < startFrame` 时直接丢弃不送 EBU R128 滤波器，到达 `endFrame` 立即停止解码），确保即使单选一首 `.flac` 分轨也是 **100% 采样级精确、零 MF Seek 误差**！
- **缓存键与失效戳**：
  - `JsonReplayGainCache.NormalizeKey` 与 `IsNormalizedDriveKey`：使用 `TrackLocator.NormalizeUpperKey`，允许合法 `D:\...\ALBUM.CUE|01` 键通过 `IsNormalizedDriveKey` 校验，保持免拷贝快路径写盘。
  - `ReplayGainOfflineDecoder.TryGetFileStamp`：普通文件返回音频文件 `(Length, LastWriteTicks)`；CUE 轨合并 `.cue` 文件与整轨音频文件的大小与修改时间（确定性 64 位组合签名），任一文件变动即自动触发缓存失效。
- **标签优先级保护**：
  - `ReplayGainTagReader.ReadFromFile(path)`：遇到 CUE 虚拟分轨时，**绝不读取整轨音频文件的 `REPLAYGAIN_TRACK_GAIN` / `R128_TRACK_GAIN` / `REPLAYGAIN_TRACK_PEAK`**（因为那是整张专辑合并计算的值，会严重污染单曲响度）；仅允许在存在时读取整轨文件的 `REPLAYGAIN_ALBUM_GAIN` / `REPLAYGAIN_ALBUM_PEAK`（`R128_ALBUM_GAIN`），单曲增益完全由按分轨扫描落盘的本地缓存提供。

#### 5.5.5 本地歌词加载（`LyricsService`）
- 改造 `LyricsService.LoadCoreAsync(string audioFilePath, CancellationToken ct)`：
  - 普通音频文件：逻辑 100% 不变（新格式 `.m4a` / `.ogg` / `.opus` / `.aiff` 自动支持外部 `.lrc` 与 `ATL.Track.Lyrics` 内嵌歌词）。
  - CUE 虚拟分轨（`TrackLocator.TryParseCueTrack` 命中）：
    1. 校验 `TrackLocator.Exists(audioFilePath)` 并从 `CueSheetCache` 读取分轨的 `Title`、`Artist` 与 `.cue` 所在目录 `cueDir`；
    2. 在 `cueDir` 下按既有命名候选顺序（`艺术家 - 曲名` / `艺术家-曲名` / `曲名 - 艺术家` / `曲名` 及非法字符清理变体）查找 `.lrc`；
    3. 按顺序在设置配置的外部 `LyricsFolders` 中执行同样候选查找；
    4. 跳过整轨音频内嵌歌词回落（避免将整轨或错位歌词误套给单首分轨）。

---

## 6. 交付验证与测试策略

所有新增单元测试均使用**纯代码在临时目录动态合成的真实规范音频样本**（零外部版权音频文件依赖，100% 确定性）：
1. **格式与解码器单元测试**：
   - `AiffAudioSource`：合成 16-bit / 24-bit Big-Endian PCM AIFF 测试文件，验证格式、时长、精确帧 Seek 与采样数值一致；
   - `OggOpusAudioSource` + `OggContainerReader`：通过已引入的 `Concentus` `OpusEncoder` 动态编码合成标准 RFC 7845 `.opus`（含非零 `pre_skip`、非零 `output_gain`、跨页 packet 及尾页截断，以及 `.ogg` 后缀封装的 Opus），验证魔数识别、总时长、浮点值、80 ms 预热精确 Seek 与尾帧无越界；
   - `VorbisAudioSource`：内置极小合法 Ogg Vorbis 测试流字节（< 4 KB，440 Hz 正弦波）验证解码、归零重置、尾页 Seek 异常防护；
   - `MediaFoundationAudioSource`（`.m4a`）：集成校验（或环境可用时验证 Windows MF `.m4a` 解码，不依赖固定硬件）。
2. **外部 `.cue` 解析与编码测试**：
   - UTF-8 / UTF-16 BOM / Shift-JIS（日文假名+汉字）/ GBK（中文）自动探测；
   - `PREGAP` / `INDEX 00` / `INDEX 01`、`MM >= 100` 超长整轨、非 `AUDIO` 数据轨忽略、`FILE` 扩展名不匹配同主名回退、`REM DATE` / `REM GENRE` / `REM DISCNUMBER`；
   - 散轨镜像 CUE 识别跳过 vs 整轨 CUE 隐藏原整轨文件 vs 多 `.cue` 冲突确定性去重 vs 损坏/不支持格式（`.ape`）容错不隐藏有效音频。
3. **切片播放、同整轨顺播流接力与 ReplayGain 测试**：
   - `SlicedAudioSource` 与 `GaplessSampleProvider` 对合成 3 轨整轨 WAV/AIFF/Opus 以及模拟非精确 Seek（强制抛错/偏移）的伪 MF 源验证：顺序连播 Track 01 → Track 02 → Track 03 走同源流接力（仅打开 1 次物理源、0 次额外 Seek、拼接出的 PCM 与原整轨逐采样完全相等、0 静音帧、跨轨事件与 ReplayGain 增益切换精确无误）；跳轨 Track 01 → Track 03 或单曲循环正确退回独立切片开流；
   - ReplayGain 单遍顺序切段扫描验证不同电平的 3 轨整轨（含模拟非精确 Seek 源）仅打开 1 次物理文件即精确算出每首分轨 `TrackGain` 与整张专辑 `AlbumGain`，单选中间轨也通过前导跳帧采样级精确算出结果，并验证不误读整轨 `REPLAYGAIN_TRACK_GAIN` 标签；
   - `FolderCoverArtResolver`、`LyricsService` CUE 匹配、`LibraryScannerService` / `JsonLibraryCache` `.cue` 修改失效、`PlaylistFileService` `.m3u8` 往返、队列/插队/断点续播重启恢复全覆盖。
4. **全量门禁与真机验收**：
   - `tools/verify-gates.ps1 -Full` + `Category=AudioDevice` 全部通过（0 警告 0 错误）；
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1` 全指标通过（`M5 Core+WPF = 0`）；
   - Release 单文件发布验证体积与运行正常，并产出 `docs/PHASE42-ACCEPTANCE.md`、更新 `docs/PROJECT.md` 与 `README.md`。

---

## 7. 留给实施者的合理自主空间

- `OggContainerReader` / `OggOpusAudioSource` 的内部缓冲布局、页头 CRC32 是否开启校验（建议只做 sync/version/header 结构校验以兼顾容错与解码速度）及二分查找步长细节；
- `CueSheetCache` 的容量淘汰策略（LRU 或定长字典清理）与具体并发锁选型；
- `CompositeAudioSourceFactory` 与 `CompositeReplayGainAudioDecoder` 之间的内部共享 helper 组织方式（遵循单一职责且单文件 ≤ 600 LOC）；
- 测试用合成音频夹具的具体构造方式。
