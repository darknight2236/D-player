# Phase 39 设计文档：ReplayGain 响度均衡与本地 EBU R128 扫描（Core + WPF）

- **状态**：已确认（2026-12-24）
- **日期**：2026-12-24
- **范围**：`D-player.Core`（ReplayGain 配置/模型、纯 C# `ITU-R BS.1770-5` / ReplayGain 2.0 响度与 4× True Peak 分析器、`ATL.Track` 已有标签解析器、独立本地侧车缓存 `replaygain-cache.json` + JSON 源生成、后台可取消扫描服务 `IReplayGainService`、`GaplessSampleProvider` 槽位级采样精确增益与无锁斜坡平滑、`PlayerViewModel.ReplayGain.cs` 状态/详情与扫描进度属性、`PlaylistViewModel`/`PlaylistsViewModel`/`MainViewModel` 上下文协同与退出清理）+ WPF 主壳（`Views/Controls/TrackInfoView.xaml` 中文状态与详细 ToolTip、`Views/Dialogs/SettingsDialog.xaml` + `SettingsDialog.ReplayGain.cs` 响度设置与缓存/扫描管理卡片、`Views/Controls/LibraryView.xaml` + `LibraryView.ReplayGainMenu.cs`、`Views/Controls/PlaylistView.xaml` + `PlaylistView.ContextMenu.cs`、`Views/Controls/PlaylistsSidebarView.xaml(.cs)` 右键扫描入口及内容区底部非阻塞扫描进度条）
- **基线**：`master`（`34705a8`，Phase 38 已合入），测试基线 **679 默认 + 9 真实音频 = 688**

---

## 1. 意图与背景

截至 Phase 38，D-player 已具备 WASAPI 共享/独占、ASIO 直通、采样级无缝播放（Gapless）、系统媒体集成（SMTC/快捷键/深色托盘）、纯本地双语歌词、多碟音乐库以及正在播放队列与临时插队能力。但在跨年代专辑、混播歌单或临时插队听歌时，不同录音母带之间的整体响度落差依然会导致频繁手动拧音量旋钮。

用户曲库中既有部分已带 ReplayGain 标签的文件，也存在大量没有响度标签的本地音频文件，且明确偏好：
- **绝不修改原始音频文件**，本地扫描结果统一落盘到独立缓存；
- **手动触发扫描**（不做未经请求的静默后台全盘解码），但支持在设置弹窗、音乐库与歌单多处按需发起后台非阻塞扫描；
- **设置弹窗统一配置，主界面保持克制**——底栏不增开关按钮，而在右侧 `TrackInfoView` 以清晰易懂的中文呈现当前生效状态与悬停详情；
- **完整保留歌曲原始动态与 Hi-Fi 透明性**：纯固定线性缩放，关闭或净增益为 `0 dB` 时完全零开销透明旁路。

---

## 2. 目标、非目标与硬约束

### 2.1 目标
- **标准一致的纯 C# 本地响度引擎**：
  - 实现 `ITU-R BS.1770-5` / `EBU R128` 门控综合响度与 4× 过采样 True Peak（真峰值）算法，按 **ReplayGain 2.0（`-18.0 LUFS`）** 参考电平换算增益；
  - 支持任意采样率精确 K-weighting 系数（完整覆盖 44.1 / 48 / 88.2 / 96 / 192 kHz Hi-Res）与单声道/立体声/多声道权重；
  - 复用现有 `IAudioSourceFactory` / `MediaFoundationReader` 离线解码，覆盖全部 5 种白名单音频格式（`.mp3 / .wma / .flac / .aac / .wav`），零新增 NuGet 包、零原生 DLL/外部工具。
- **已有标签优先 + 独立本地侧车缓存**：
  - 播放与扫描时优先读取音频文件已有的标准 ReplayGain 标签（ID3v2 TXXX / Vorbis Comment / APEv2 / ASF 及 `R128_*` 换算）；
  - 无标签（或文件仅含单曲标签而缺少专辑标签）时，由 `%LocalAppData%\D-player\replaygain-cache.json` 补齐，通过 `(FileSizeBytes, LastWriteTimeUtcTicks)` 自动校验缓存有效性；
  - 绝不修改、重命名或写入任何原始音频文件，亦不修改 `library-cache.json`。
- **完整回放策略与无缝采样边界精确切换**：
  - 支持 **关闭（Off）/ 自动（Auto）/ 单曲（Track）/ 专辑（Album）** 四种模式（默认关闭，开启后推荐「自动」）；
  - 支持两档前置增益（**有响度数据时 / 无响度数据时**，范围 `-12.0 ~ +12.0 dB`，步进 `0.5 dB`，默认均 `0.0 dB`）与 **防削波峰值限制（Prevent Clipping，默认开启）**；
  - 与 Phase 34 无缝播放深度协同：同规格无缝切歌时，前曲最后一帧与后曲第一帧在**精确采样边界**切换各自增益；同一曲目播放途中修改设置、切换随机模式或后台刚扫完当前曲目时，以约 `10 ms` 极短线性斜坡无锁平滑过渡，不断流、无咔哒声；
  - WASAPI 共享、WASAPI 独占、ASIO 三态输出全部透明受益；关闭或净增益 `≈ 0 dB` 时完全跳过样本乘法，保零开销透明旁路。
- **完整版手动扫描体验**：
  - 设置弹窗「响度均衡」卡片：配置全部回放参数，展示本地缓存统计、实时扫描进度条，提供「扫描音乐库 / 取消扫描」与「清空缓存」；
  - 音乐库右键（专辑瓷砖、专辑详情头部、搜索专辑 → `扫描专辑响度`；艺术家列表、搜索艺术家 → `扫描艺术家响度`；专辑曲目、搜索单曲 → `扫描曲目响度`）、歌单曲目右键（单选/多选 → `扫描响度`）与侧栏歌单右键（`扫描歌单响度`）；
  - 后台非阻塞低优先级有限并发执行（不抢占实时音频播放线程），关闭设置窗不中断扫描，取消时保留已扫成果并原子落盘；音乐库与歌单底部仅在扫描中/刚结束短暂呈现极轻量中文进度条与「取消」按钮。
- **主界面直白中文状态展示**：
  - 右侧 `TrackInfoView` 仅在开启响度均衡**且当前曲目命中有效响度数据（文件标签或本地缓存）**时展示中文状态：展开态在采样率行下方居中展示（如 `响度均衡 · 专辑 -6.2 dB`、`响度均衡 · 单曲 +1.8 dB`），收起封面态在副信息行紧凑附带（如 `艺术家 · 44,100 Hz · 响度 -6.2 dB`），均配详细中文悬停 `ToolTip`；响度均衡关闭或当前曲目没有响度数据时一律隐藏不占布局，不显示“未扫描”等提示。

### 2.2 非目标
- **绝不向音频文件写回 ReplayGain 标签**（零侵入原文件；如未来需要作为独立可选动作再另立阶段）。
- **不做未经用户触发的静默自动扫描**（启动、导入、切歌均不自动触发解码计算）。
- **不做动态范围压缩（DRC）、自动增益控制（AGC）或硬限幅器**：仅做恒定线性增益与基于峰值的静态防削波缩放。
- **不在底部 `PlayerBar` 添加开关或快捷按钮**（保持窄窗 600px 三档零碰撞布局不受影响）。
- **不扩展 `IPlaybackService` 成员数**（`M4` 严格维持 `25` 成员）、**不修改 `Track` / `LibraryCacheEntry` / `library-cache.json`**、**不修改冻结的 `D-player.WinUI/`**。

### 2.3 硬约束
- **零新增 NuGet 包**（继续仅依赖既有 `NAudio.* 3.4.0`、`z440.atl.core 8.1.0`、`CommunityToolkit.Mvvm 8.4.2`、`Microsoft.Extensions.* 11.0.1`）。
- `D-player.Core` 与 `Tests` 保持 `net11.0-windows`（100% WPF-free / WinRT-free）。
- 冻结的 `D-player.WinUI/` 保持 **0 文件 diff**，通过 `tools/verify-gates.ps1 -Full`（门禁 3 零警告零错误）。
- 所有既有公共构造器与静态入口保持源码/测试向后兼容（新增 DI 依赖一律放末尾并给 `= null` 默认值，保证 688 条既有测试零破坏）。
- 耦合审计不变量：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25 members`、`M5` 零新增 `> 600 LOC` 文件、`M6 = none`。
- 全仓手写源码零 `#pragma warning disable` / `<NoWarn>`。

---

## 3. 备选方案与选型

| 方案 | 核心做法 | 关键权衡 | 结论 |
|---|---|---|---|
| **方案一（选定）** | 独立 `IReplayGainService` + 独立 `replaygain-cache.json` + **`GaplessSlot` 源头槽位绑定轻量无锁增益缩放** | 统一覆盖库内专辑与库外歌单散歌；无缝切歌在精确采样边界零错位换增益；设置变更与扫描命中实时无锁平滑生效不断流；`IPlaybackService` 零膨胀、`library-cache.json` 与 WinUI 零改动。`GaplessSampleProvider` 仅增加几十行轻量挂点（计算抽独立纯类）。 | **采用** |
| 方案二 | 在 `GaplessSampleProvider` 与 `EqualizerSampleProvider` 之间插入独立后置 `ReplayGainSampleProvider`，`IPlaybackService` 增属性 | 类图与 EQ 对称，但无缝切歌跨在单个音频缓冲（10–20 ms）中间时会产生缓冲级响度错位；若为消灭错位而下沉到槽位内，则实质退化为方案一，且扩大 `IPlaybackService` 接口宽度。 | 放弃 |
| 方案三 | 将 ReplayGain 字段并入 `Track` 与 `library-cache.json` | 少一个 JSON 文件，但 `library-cache.json` 无法覆盖音乐库根目录以外的普通歌单散歌，还会迫使旧库缓存整库重建，并与实时文件夹监听生命周期耦合。 | 放弃 |

---

## 4. Core 数据模型与持久化契约（`D-player.Core`）

### 4.1 配置模型（`D-player.Core/Models/ReplayGainModels.cs` & `Configuration/AppSettings.cs`）

```csharp
public enum ReplayGainMode
{
    Off = 0,
    Auto = 1,
    Track = 2,
    Album = 3,
}

public enum ReplayGainDataSource
{
    None = 0,
    FileTag = 1,
    LocalCache = 2,
    Merged = 3, // 单曲取自文件标签、专辑字段由本地缓存补齐（或反之）
}

public sealed record ReplayGainConfig
{
    public ReplayGainMode Mode { get; init; } = ReplayGainMode.Off;
    public double PreampWithRgDb { get; init; } = 0.0;
    public double PreampWithoutRgDb { get; init; } = 0.0;
    public bool PreventClipping { get; init; } = true;

    public bool IsEnabled => Mode != ReplayGainMode.Off;

    public static ReplayGainConfig Create(
        ReplayGainMode mode,
        double preampWithRgDb,
        double preampWithoutRgDb,
        bool preventClipping) => new()
    {
        Mode = Enum.IsDefined(mode) ? mode : ReplayGainMode.Off,
        PreampWithRgDb = Math.Clamp(double.IsFinite(preampWithRgDb) ? preampWithRgDb : 0.0, -12.0, 12.0),
        PreampWithoutRgDb = Math.Clamp(double.IsFinite(preampWithoutRgDb) ? preampWithoutRgDb : 0.0, -12.0, 12.0),
        PreventClipping = preventClipping,
    };
}
```

`ReplayGainModes` 静态归一化辅助（镜像 `AudioOutputModes`）：
- `ParseOrDefault(string? value)`：忽略大小写映射 `"Off"` / `"Auto"` / `"Track"` / `"Album"`，未知/空值安全回落 `ReplayGainMode.Off`。
- `ToSettingValue(this ReplayGainMode mode)`：返回对应标准字符串。

`AppSettings` 末尾追加 4 个向后兼容字段（旧 `settings.json` 缺失时沿用安全默认值，`JsonContractParityTests` 同步补入反射/源生成一致性断言）：
```csharp
// ====== Phase 39: ReplayGain 响度均衡 ======
public string ReplayGainMode { get; init; } = "Off";
public double ReplayGainPreampWithRgDb { get; init; } = 0.0;
public double ReplayGainPreampWithoutRgDb { get; init; } = 0.0;
public bool ReplayGainPreventClipping { get; init; } = true;
```

### 4.2 响度数据、解析结果与缓存模型

```csharp
public sealed record ReplayGainTrackData(
    double? TrackGainDb,
    double? TrackPeak,
    double? AlbumGainDb,
    double? AlbumPeak,
    ReplayGainDataSource TrackSource = ReplayGainDataSource.None,
    ReplayGainDataSource AlbumSource = ReplayGainDataSource.None)
{
    public static readonly ReplayGainTrackData Empty = new(null, null, null, null);
    public bool HasTrackGain => TrackGainDb.HasValue;
    public bool HasAlbumGain => AlbumGainDb.HasValue;
    public bool HasAnyGain => HasTrackGain || HasAlbumGain;
}

public sealed record ReplayGainResolution(
    bool IsEnabled,
    ReplayGainMode RequestedMode,
    ReplayGainMode EffectiveMode,     // Auto 会解析为 Track 或 Album；Off 为 Off
    bool UsedAlbumFallbackToTrack,    // 目标为专辑但缺专辑增益而回退到单曲增益
    bool HasGainData,
    ReplayGainDataSource ActiveDataSource,
    double? RawGainDb,
    double? Peak,
    double PreampDb,
    double AppliedGainDb,
    float LinearGain,
    bool WasClippingPrevented)
{
    public static readonly ReplayGainResolution Disabled = new(
        IsEnabled: false,
        RequestedMode: ReplayGainMode.Off,
        EffectiveMode: ReplayGainMode.Off,
        UsedAlbumFallbackToTrack: false,
        HasGainData: false,
        ActiveDataSource: ReplayGainDataSource.None,
        RawGainDb: null,
        Peak: null,
        PreampDb: 0.0,
        AppliedGainDb: 0.0,
        LinearGain: 1.0f,
        WasClippingPrevented: false);

    /// <summary>是否走零开销透明旁路（关闭或最终净增益绝对值 &lt; 0.005 dB）。</summary>
    public bool IsBypass => !IsEnabled || Math.Abs(AppliedGainDb) < 0.005;
}
```

本地侧车缓存文件：`%LocalAppData%\D-player\replaygain-cache.json`（路径取自 `DPlayerDataPaths.Directory`，WPF 壳与 WinUI 壳天然隔离），由 `DPlayerJsonContext` 源生成序列化：
```csharp
public sealed record ReplayGainCacheEntry(
    long FileSizeBytes,
    long LastWriteTimeUtcTicks,
    double? TrackGainDb,
    double? TrackPeak,
    double? AlbumGainDb,
    double? AlbumPeak,
    bool IsScanFailed = false);

public sealed record ReplayGainCacheDocument
{
    public int SchemaVersion { get; init; } = 1;
    public Dictionary<string, ReplayGainCacheEntry> Entries { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);
}
```
- **键规范化**：与 `JsonLibraryCache` 同口径——`Path.GetFullPath(path).ToUpperInvariant()`，避免大小写或相对分隔符产生重复条目。
- **失效校验**：查询或判断是否跳过扫描时，比对当前磁盘文件的 `FileInfo.Length == entry.FileSizeBytes && FileInfo.LastWriteTimeUtc.Ticks == entry.LastWriteTimeUtcTicks`；不一致视为过期并忽略。
- **损坏文件失败哨兵（`IsScanFailed`）**：当某存在文件在扫描中因损坏/无法解码而失败时，以当前 `(FileSizeBytes, LastWriteTimeUtcTicks)` 写入 `IsScanFailed = true`（增益与峰值均为 `null`）；播放解析与 `CachedTrackCount` 计数均将 `IsScanFailed == true` 视为无缓存数据，而全库/专辑批量扫描遇到未变动的失败哨兵时直接跳过，防止单首坏文件拖着同专辑健康曲目反复重解（文件被替换/修复导致大小或时间变化后自动失效，单曲右键「扫描曲目响度」亦允许强制重试）。
- **容错契约**：`JsonReplayGainCache.LoadAsync` 绝不抛异常（文件缺失/JSON 损坏/版本号不匹配均返回空文档，不覆盖损坏文件直到用户新写入）；`SaveAsync` 复用 `JsonFileStore.WriteAtomicAsync`（`.tmp` + 原子替换）。

---

## 5. 纯 C# 算法引擎与标签解析（`D-player.Core/Services/ReplayGain/`）

为严格控制单文件行数（`<= 600 LOC`）并便于单元测试，在 `D-player.Core/Services/ReplayGain/` 目录组织纯逻辑组件（命名空间 `DPlayer.Services`，与既有 `PlaylistFiles` 目录归属一致，避免新建额外命名空间打破 M1 边基线——注：可放在 `DPlayer.Services.ReplayGain` 子命名空间，经 `Invoke-CouplingAudit.ps1` 验证第二段仍是 `Services` 层，`M2=0 / M3=0`）。

- **离线扫描解码策略（独立于实时播放热路径）**：新增内部解码抽象 `IReplayGainAudioDecoder` / `MediaFoundationReplayGainDecoder`，离线扫描时优先使用 `new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true })` 避免 MP3 / AAC / WMA / 32-bit float WAV 在进入分析器前被提前硬削波至 16-bit PCM；若 MF 针对特定编解码器拒绝浮点输出则自动回退 `new MediaFoundationReader(path)`。实时播放链 `MediaFoundationAudioSource` 保持原样零改动，确保 WASAPI Shared/Exclusive 与 ASIO 回归零风险。

### 5.1 `EbuR128Analyzer`（`ITU-R BS.1770-5` + ReplayGain 2.0 + 4× True Peak）

纯托管 DSP 实现，接收任意采样率与声道数的 interleaved `ReadOnlySpan<float>`（不依赖文件系统或 `MediaFoundationReader`，可直接用合成测试信号单测）：

1. **全采样率精确两级 K-weighting 滤波器（每声道独立，内部状态 `double`）**：
   - **Stage 1（高架 Pre-filter）**：模拟原型常数 $f_0 = 1681.974450955533$、$G = 3.999843853973347\text{ dB}$、$Q = 0.7071752369554196$：
     - $K = \tan(\pi f_0 / f_s)$，$V_h = 10^{G/20}$，$V_b = V_h^{0.4996667741545416}$，$a_0 = 1 + K/Q + K^2$
     - $b_0 = (V_h + V_b K / Q + K^2) / a_0$，$b_1 = 2(K^2 - V_h) / a_0$，$b_2 = (V_h - V_b K / Q + K^2) / a_0$
     - $a_1 = 2(K^2 - 1) / a_0$，$a_2 = (1 - K/Q + K^2) / a_0$
   - **Stage 2（RLB 高通滤波器）**：模拟原型常数 $f_0 = 38.13547087602444$、$Q = 0.5003270373238773$：
     - $K = \tan(\pi f_0 / f_s)$，$a_0 = 1 + K/Q + K^2$
     - $b_0 = 1.0$，$b_1 = -2.0$，$b_2 = 1.0$（与 ITU-R BS.1770 48 kHz 标准表及 `libebur128` 精确对齐至小数点后 8 位）
     - $a_1 = 2(K^2 - 1) / a_0$，$a_2 = (1 - K/Q + K^2) / a_0$
   - 极低采样率防御：若 `sampleRate < 8000` 或 `f0 >= sampleRate / 2.2`，跳过对应级滤波防 `tan()` 发散；处理中检测 `!double.IsFinite(x)` 归零防 NaN 扩散。
2. **声道权重 $G_i$**：
   - `1 ch`：`[1.0]`
   - `2 ch`：`[1.0, 1.0]`
   - `3 ch`：`[1.0, 1.0, 1.0]`
   - `4 ch`：`[1.0, 1.0, 1.41, 1.41]`
   - `5 ch`：`[1.0, 1.0, 1.0, 1.41, 1.41]`
   - `6 ch (5.1)`：`[1.0, 1.0, 1.0, 0.0, 1.41, 1.41]`
   - `>=7 ch`：前 3 声道 `1.0`，索引 3（LFE）`0.0`，其余 `1.41`。
3. **400 ms 窗口 / 75% 重叠（100 ms hop）门控综合响度**：
   - 每步长 `hopFrames = Math.Max(1, (int)Math.Round(sampleRate * 0.1))` 累计各声道滤波后平方和，计算该 100 ms 子块的加权均方能量 $s_k = \sum_i G_i \cdot \frac{1}{\text{hopFrames}} \sum x_{i}^2$；
   - 连续 4 个 100 ms 子块取均值即为 1 个 400 ms 块能量 $E_j = \frac{1}{4}(s_{j-3}+s_{j-2}+s_{j-1}+s_j)$；
   - **绝对门限**：$l_j = -0.691 + 10\log_{10}(E_j) > -70.0$（即 $E_j > 10^{(-70.0 + 0.691)/10}$）的块保留进 `GatedBlockEnergies` 列表；
   - **相对门限（Track & Album 共用同一纯函数）**：
     - $\bar{E}_{\text{abs}} = \text{mean}(E_j)$，$\Gamma_r = -0.691 + 10\log_{10}(\bar{E}_{\text{abs}}) - 10.0$；
     - 筛出满足 $l_j > \Gamma_r$ 的块求均值 $\bar{E}_{\text{rel}}$；
     - 综合响度 $L_{KG} = -0.691 + 10\log_{10}(\bar{E}_{\text{rel}})$；
     - **ReplayGain 2.0 换算**：$\text{GainDb} = -18.0 - L_{KG}$。
   - **短曲目与纯静音边界（设计决定）**：
     - 若整曲长度 `< 400 ms`（凑不满 4 个 100 ms 子块）且总样本数 `> 0`，将全曲作为单一块计算加权均方能量 $E_0$，若通过 `-70.0 LKFS` 绝对门限则纳入 `GatedBlockEnergies`；
     - 若最终 `GatedBlockEnergies.Count == 0`（纯静音或极微弱底噪），综合响度为 `null`（写入缓存时 `TrackGainDb = 0.0`、记录真实 `TrackPeak`，防止反复重扫纯静音曲，且**不向所属专辑贡献门控块**）。
   - **专辑综合响度**：收集同组每首有效曲目的 `GatedBlockEnergies`（1 首 5 分钟曲仅约 3000 个 `double` ≈ 24 KB），合并传入同一个 `ComputeIntegratedLoudness(IEnumerable<double>)` 计算 `AlbumGainDb`，`AlbumPeak = max(TrackPeak)`；若组内无任何通过门限的块则 `AlbumGainDb = 0.0`。
4. **4× 过采样 True Peak（ITU-R BS.1770-5 Annex 2）**：
   - 使用标准 48-tap 4-phase（每相 12-tap）低通插值 FIR 系数表：
     - `sampleRate <= 48_000`：计算全部 4 相（4× 过采样）；
     - `48_000 < sampleRate <= 96_000`：计算相 0 与相 2（2× 过采样，带宽等效 192 kHz）；
     - `sampleRate > 96_000`：直接取原始样本绝对值（1× Sample Peak，符合 BS.1770-5 高采样率规范）；
   - 每样本同步更新 `max(samplePeak, interpolatedPeak)`，每声道维护 12 帧小型循环历史缓冲，处理结束时补送 11 帧零样本冲刷滤波器尾延迟（确保曲尾脉冲不漏检）。

### 5.2 已有 ReplayGain 标签读取（`ReplayGainTagReader`）

依托既有 `z440.atl.core 8.1.0` 读取 `ATL.Track.AdditionalFields`（零修改文件、只读打开、异常一律兜底返回 `ReplayGainTrackData.Empty`）：
- **键名匹配规则**：对所有 key 执行 `Trim()`、剥离可能存在的 `TXXX:` 前缀并转大写匹配：
  - `REPLAYGAIN_TRACK_GAIN` / `REPLAYGAIN_ALBUM_GAIN`：去除末尾可选 `dB`（大小写不敏感）与空格后按 `CultureInfo.InvariantCulture` 解析 `double`，校验 `double.IsFinite` 且在合理范围 `[-60, +60]`；
  - `REPLAYGAIN_TRACK_PEAK` / `REPLAYGAIN_ALBUM_PEAK`：按 `CultureInfo.InvariantCulture` 解析 `double`，校验 `double.IsFinite && > 0 && <= 10.0`；
  - **R128 兼容回落**：仅当对应 `REPLAYGAIN_*_GAIN` 缺失时，尝试读取 `R128_TRACK_GAIN` / `R128_ALBUM_GAIN`（Q7.8 有符号整数，换算公式 `gainDb = rawInt / 256.0 + 5.0`，将 `-23 LUFS` 对齐至 `-18 LUFS`）。
- **与本地缓存的合并规则（字段级优先级）**：
  - `TrackGain / TrackPeak`：文件标签有 `TrackGainDb` → 取文件标签（`TrackSource = FileTag`）；否则若本地缓存有效且含 `TrackGainDb` → 取本地缓存（`TrackSource = LocalCache`）；
  - `AlbumGain / AlbumPeak`：文件标签有 `AlbumGainDb` → 取文件标签（`AlbumSource = FileTag`）；否则若本地缓存有效且含 `AlbumGainDb` → 取本地缓存（`AlbumSource = LocalCache`）；
  - **重要一致性守卫**：同一级别的 Gain 与 Peak 成对取自同一来源（不把文件标签的 Gain 配上缓存的 Peak）。

### 5.3 纯函数增益计算器（`ReplayGainCalculator`）

`Compute(ReplayGainConfig config, ReplayGainTrackData data, bool preferAlbumGain)`：
1. 若 `!config.IsEnabled`（`Mode == Off`）→ 返回 `ReplayGainResolution.Disabled`；
2. 确定期望级别：
   - `Track` → 目标单曲；
   - `Album` → 目标专辑；
   - `Auto` → `preferAlbumGain ? 专辑 : 单曲`；
3. 按目标级别选取 `(rawGain, peak, source, effectiveMode, usedFallback)`：
   - 目标专辑且 `data.HasAlbumGain` → 使用 `AlbumGainDb / AlbumPeak / AlbumSource`，`EffectiveMode = Album`；
   - 目标专辑但 `!data.HasAlbumGain && data.HasTrackGain` → 回退使用 `TrackGainDb / TrackPeak / TrackSource`，`EffectiveMode = Track`，`UsedAlbumFallbackToTrack = true`；
   - 目标单曲且 `data.HasTrackGain` → 使用 `TrackGainDb / TrackPeak / TrackSource`，`EffectiveMode = Track`；
   - 目标单曲但 `!data.HasTrackGain && data.HasAlbumGain` → **仅在无单曲增益而有专辑增益时**作为兜底使用 `AlbumGainDb / AlbumPeak`（`EffectiveMode = Album`）；
   - 均无增益 → `HasGainData = false`，`ActiveDataSource = None`，`EffectiveMode = (目标专辑 ? Album : Track)`；
4. 合成增益与防削波：
   - `preampDb = hasGainData ? config.PreampWithRgDb : config.PreampWithoutRgDb`；
   - `targetDb = (rawGain ?? 0.0) + preampDb`；
   - 钳制至安全范围 `[-30.0, +18.0]`；
   - `linear = Math.Pow(10.0, targetDb / 20.0)`；
   - 若 `config.PreventClipping && peak is > 0`:
     - 若 `linear * peak > 1.0`：`linear = 1.0 / peak`，`wasClippingPrevented = true`，`appliedDb = 20.0 * Math.Log10(linear)`；
     - （注意：若原始录音本身峰值 `peak > 1.0` 且 `targetDb == 0` 导致 `linear * peak > 1.0`，防削波也会轻微下调至 `1.0 / peak` 保护 DAC 避免间采样削波）；
   - 若 `Math.Abs(appliedDb) < 0.005`：`appliedDb = 0.0`，`linear = 1.0`。

---

## 6. 服务架构、无缝播放集成与后台扫描（`D-player.Core`）

### 6.1 `IReplayGainService`（Singleton DI 服务）

统一收口配置快照、曲目数据解析、播放上下文同步与手动扫描调度（`ServiceCollectionExtensions.AddDPlayerCore` 注册 `IReplayGainService → ReplayGainService` 与 `IReplayGainCache → JsonReplayGainCache`，无未消费服务，`M6 = none`）：

```csharp
public sealed record ReplayGainPlaybackSnapshot(
    string? FilePath,
    ReplayGainTrackData TrackData,
    bool PreferAlbumGain,
    ReplayGainResolution Resolution)
{
    public static readonly ReplayGainPlaybackSnapshot Empty =
        new(null, ReplayGainTrackData.Empty, false, ReplayGainResolution.Disabled);
}

public interface IReplayGainService : IDisposable
{
    ReplayGainConfig Config { get; }
    ReplayGainScanSnapshot ScanSnapshot { get; }
    ReplayGainPlaybackSnapshot CurrentPlaybackState { get; }
    int CachedTrackCount { get; } // 仅统计 IsScanFailed == false 的有效缓存曲目数

    /// <summary>更新运行时配置（设置保存或启动加载时调用，无锁实时广播给播放链与 UI）。</summary>
    void UpdateConfig(ReplayGainConfig config);

    /// <summary>加载本地缓存到内存（惰性幂等，供初始化或首次查询调用）。</summary>
    Task EnsureCacheLoadedAsync(CancellationToken ct = default);

    /// <summary>
    /// 解析指定曲目的响度数据（文件标签优先，本地缓存补齐；不抛异常）。
    /// 仅限在后台线程池（建链、无缝预装、扫描线程）调用，严禁在 UI 线程直接调用。
    /// </summary>
    ReplayGainTrackData ResolveTrackData(string filePath);

    /// <summary>为即将 LoadAsync 的主曲目登记播放上下文（由 LoadAsync 入口同步消费）。</summary>
    void StageActivePlaybackContext(string filePath, bool preferAlbumGain);
    bool ConsumeActivePlaybackContext(string filePath);

    /// <summary>为即将 SetNextTrackAsync 的预装下一曲登记播放上下文（由 SetNextTrackAsync 入口同步消费）。</summary>
    void StageNextPlaybackContext(string filePath, bool preferAlbumGain);
    bool ConsumeNextPlaybackContext(string filePath);

    /// <summary>曲目播放途中上下文变化（如用户切换 Shuffle）时，通知播放链更新当前活跃槽。</summary>
    void NotifyActiveContextChanged(bool preferAlbumGain);

    /// <summary>已预装的下一曲上下文变化（如曲中切 Shuffle 刚好仍指向同一首曲目）时，无锁更新预装槽无需重开解码器。</summary>
    void UpdateNextPlaybackContext(string filePath, bool preferAlbumGain);

    /// <summary>
    /// 由 NAudioPlaybackService 作为单一事实源上报当前生效槽位状态（Load / Gapless 切槽 / 热切 / 实时更新 / Unload 清空）；
    /// PlayerViewModel 直接消费此状态，保证 UI 与 DSP 100% 一致且 UI 线程零磁盘 IO。
    /// </summary>
    void ReportActivePlaybackState(
        string? filePath,
        ReplayGainTrackData trackData,
        bool preferAlbumGain,
        ReplayGainResolution resolution);

    /// <summary>入队手动扫描批次（支持单曲、多曲、专辑、艺术家或全库；已有任务在跑时安全追加）。</summary>
    void EnqueueScan(ReplayGainScanRequest request);

    /// <summary>取消全部进行中与排队的扫描任务（已完成的曲目立即落盘保留）。</summary>
    void CancelScan();

    /// <summary>清空本地 replaygain-cache.json 并通知播放链与 UI 刷新状态。</summary>
    Task ClearCacheAsync(CancellationToken ct = default);

    /// <summary>应用关闭清理：取消扫描、等待工作线程退出并 flush 缓存。</summary>
    Task CleanupAsync();

    event Action<ReplayGainConfig>? ConfigChanged;
    event Action<bool>? ActiveContextChanged;
    event Action<string, bool>? NextContextChanged;
    event Action<ReplayGainPlaybackSnapshot>? ActivePlaybackStateChanged;
    event Action<IReadOnlySet<string>>? TrackDataUpdated;
    event Action<ReplayGainScanSnapshot>? ScanStateChanged;
}
```

### 6.2 「自动模式」上下文判定规则（`ReplayGainContextHelper`）

在 `PlaylistViewModel`、`PlaylistsViewModel` 与 `MainViewModel` 共用纯函数判定 `preferAlbumGain`：
1. 若 `shuffleEnabled == true` 或 `isUpNext == true` → **`false`**（随机或临时插队一律走单曲增益）；
2. 若当前曲目 `string.IsNullOrWhiteSpace(track.Album)` → **`false`**（无专辑标签的散歌不误判为同一张专辑）；
3. 若队列内 `queue.Count >= 2`：检查 `index - 1` 或 `index + 1`（相邻曲目）是否存在与当前曲 `LibraryIdentity.AlbumComparer.Equals(LibraryIdentity.AlbumOf(track), LibraryIdentity.AlbumOf(neighbor))` → 命中则 **`true`**；
4. 若队列仅 1 首曲目但来自单专辑库播放上下文（`isLibraryPlayback` 且 `Album` 非空）→ **`true`**；否则 **`false`**。

**6 处调用点全覆盖（零遗漏）**：
- `PlaylistViewModel.PlayTrackAtAsync`（`_player.LoadAsync(meta)` 前）→ `StageActivePlaybackContext(meta.FilePath, ComputePreferAlbumForIndex(index))`
- `PlaylistViewModel.Gapless.cs` `RefreshGaplessNextTrack()` / `ArmCandidateAsync`：`GaplessCandidate` 增加 `bool PreferAlbumGain` 字段并在本地同步记录 `_armedPreferAlbumGain`。当路径、UpNext 与 RepeatOne 标记均相同但 `_armedPreferAlbumGain != candidate.PreferAlbumGain`（例如曲中切换 Shuffle 刚好仍指向同一首下一曲或处于单曲循环）时，不重开解码器，直接调用 `_replayGainService?.UpdateNextPlaybackContext(candidate.Track.FilePath, candidate.PreferAlbumGain)` 更新已预装槽位；正常预装则在 `_player.SetNextTrackAsync(enriched)` 前调 `StageNextPlaybackContext`
- `PlaylistsViewModel.UpNext.cs` `PlayUpNextTrackCoreAsync`（`_player.LoadAsync(resolved)` 前）→ `StageActivePlaybackContext(resolved.FilePath, false)`
- `PlaylistsViewModel.UpNext.Gapless.cs`（`_player.SetNextTrackAsync(enriched)` 前）→ `StageNextPlaybackContext(enriched.FilePath, false)`
- `MainViewModel.RestoreLastPlayedAsync`（两处 `_player.LoadAsync(..., attachOutput: false)` 前）→ 插队续播传 `false`，歌单/库续播按 `owner` 与当前 `ShuffleEnabled` 计算后登记
- `PlaylistsViewModel.OnShuffleEnabledChanged`（以及曲目进入/离开 `ActiveUpNextTrack`）→ 调 `NotifyActiveContextChanged(...)` 实时刷新在播槽位（同时既有 `RefreshGaplessNextTrack()` 同步更新预装槽上下文）。

### 6.3 `GaplessSampleProvider` 槽位级精准增益与无锁平滑（方案一核心）

- **链路拓扑保持不变**：
  `GaplessSampleProvider`（内置槽位级 ReplayGain 缩放） → `EqualizerSampleProvider` → `SampleAggregator` → `VolumeSampleProvider` → `IWavePlayer`。
  （置于 EQ 和频谱之前的好处：不同响度曲目进入 EQ 与 32 柱频谱时电平基准统一，频谱不会因某首老专辑偏轻而萎缩，也不易把 EQ 推向削波。）
- **每个 `GaplessSlot` 附带**：
  - `ReplayGainTrackData TrackData`（可原子替换为扫描刚产出的新数据）；
  - `bool PreferAlbumGain`（可原子更新，响应途中切换 Shuffle）；
  - `float TargetLinearGain`（由当前 `ReplayGainConfig` + `TrackData` + `PreferAlbumGain` 通过 `ReplayGainCalculator.Compute` 算出并 `Volatile.Write`）；
- **音频线程 `Read(Span<float> buffer)` 热路径**：
  - 维护音频线程独占字段 `_currentLinearGain`（初始化为首个活跃槽的 `TargetLinearGain`）；
  - 每次读出当前活跃槽切片 `slice = buffer.Slice(totalRead, read)` 后：
    - 读取 `float target = active.TargetLinearGain`；
    - **快路径透明旁路**：若 `_currentLinearGain == 1.0f && target == 1.0f` → **零运算直接跳过**！
    - **恒定增益**：若 `_currentLinearGain == target` → 调用 `ReplayGainProcessor.ApplyConstant(slice, target)`（纯向量化友好循环，零分配）；
    - **同曲中途平滑斜坡**：若 `_currentLinearGain != target` → 以步长 `rampFrames = Math.Max(1, WaveFormat.SampleRate / 100)`（约 `10 ms`）按帧线性插值平滑逼近 `target`，消除设置变更或后台刚扫完当前曲目时的瞬间咔哒声；
  - **无缝切槽（A → B）瞬间**：
    - `activeSlot` 原子切到 `next` 后，**直接把 `_currentLinearGain = next.TargetLinearGain`**，使曲目 B 从第 0 个样本起就精确使用 B 的增益，没有任何跨曲斜坡拖尾，达成 100% 采样级精确无缝！
- **`NAudioPlaybackService` 接入（`IPlaybackService` 严格维持 25 成员 0 膨胀）**：
  - `[ActivatorUtilitiesConstructor]` 构造器末尾新增可选参数 `IReplayGainService? replayGainService = null`；
  - `LoadAsync` 入口第一行同步消费 `preferAlbum = _replayGainService?.ConsumeActivePlaybackContext(track.FilePath) ?? false`，在线程池 `BuildChain` 内同步调用 `_replayGainService?.ResolveTrackData(track.FilePath)` 并写入初始槽；
  - `SetNextTrackAsync` 入口第一行同步消费 `nextPreferAlbum = _replayGainService?.ConsumeNextPlaybackContext(track.FilePath) ?? false`，在 `PrepareNextOnChainAsync` 后台线程内同步解析下一曲 `ReplayGainTrackData` 并写入预装槽；
  - `SwitchOutputAsync` 与 `AttachOutputAndPlayAsync` 热切/补挂时，通过 `SnapshotActiveState` 原样带出当前活跃槽的 `(TrackData, PreferAlbumGain)`，确保热切输出设备或模式后 ReplayGain 状态丝毫不丢；
  - 订阅 `IReplayGainService.ConfigChanged`、`ActiveContextChanged`、`NextContextChanged`、`TrackDataUpdated`（`Dispose()` 时解绑）：
    - `ConfigChanged` / `ActiveContextChanged`：无锁刷新 `activeSlot`（`ConfigChanged` 同步刷新 `nextSlot`）并立刻调 `_replayGainService.ReportActivePlaybackState(...)`；
    - `NextContextChanged`：若当前链 `nextSlot` 路径匹配，无锁更新 `nextSlot.PreferAlbumGain` 与 `TargetLinearGain`；
    - `TrackDataUpdated`：仅当命中 `activeSlot` 或 `nextSlot` 路径时在后台线程池重读解析并回填对应槽位，若命中 `activeSlot` 同步上报 `ReportActivePlaybackState(...)`（零冗余 IO、不阻塞 UI 线程）；
  - **单一事实源上报点**：`LoadAsync` 链安装后、`PublishTransitionOnUiThread` 无缝切槽发布同批次、`SwitchOutputAsync` / `AttachOutputAndPlayAsync` 恢复后、实时配置/上下文/扫描命中刷新时，以及 `Unload()` / `Dispose()` 清空时，均由 `NAudioPlaybackService` 调用 `_replayGainService.ReportActivePlaybackState(...)` 驱动 UI，彻底保证 DSP 与主界面显示 100% 同步。

### 6.4 手动后台扫描调度器（`ReplayGainScanCoordinator`）

- **请求粒度与分组规则（消除未知专辑污染）**：
  - `ReplayGainScanGroup(string? AlbumKey, bool ComputeAlbumGain, bool ForceRetryFailed, IReadOnlyList<string> FilePaths)`；
  - **音乐库专辑 / 艺术家 / 全库扫描**（数据直接取自 `LibraryViewModel.Albums` 内存分组快照，天然复用 Phase 27/33 多碟归并，`ReplayGainService` 零磁盘目录扫描依赖）：
    - 若 `album.IsUnknown == true`（同目录无 `Album` 标签的零散歌曲合集）→ **严格降级为 `ComputeAlbumGain = false`**（逐曲只算各自 `TrackGain / TrackPeak`，绝不写入目录级假 `AlbumGain` 污染「专辑模式」）；
    - 若 `!album.IsUnknown && album.Tracks.Count >= 2` → `ComputeAlbumGain = true`（逐曲解码收集门控块后合并计算 `AlbumGain / AlbumPeak` 写入该组所有成功曲目）；
    - 若 `!album.IsUnknown && album.Tracks.Count == 1`（有名单曲 Single 专辑）→ `ComputeAlbumGain = true`（零额外解码成本，直接写入 `AlbumGain = TrackGain, AlbumPeak = TrackPeak`，避免专辑模式下出现“缺专辑增益已回退”）；
  - **音乐库右键单曲扫描**：`ComputeAlbumGain = false`、`ForceRetryFailed = true`（仅算该曲 `TrackGain / TrackPeak`；若本地缓存中该曲本来已有未过期的 `AlbumGain`，更新时保留原 `AlbumGain` 不误抹；且允许对之前标记失败的损坏文件显式重试一次）；
  - **歌单右键多选 / 侧栏右键整份歌单**：按 `LibraryIdentity.AlbumOf(track)` 归组——仅当 `Album` 非空且组内曲目数 `>= 2` 时设 `ComputeAlbumGain = true`，其余零散单曲（含单选 1 首专辑曲，避免拿单曲冒充完整专辑）设 `ComputeAlbumGain = false`。
- **增量跳过与部分损坏容错规则**：
  - 若文件不存在 → 记 `SkippedMissing`（计入跳过汇总不抛异常）；
  - 若 `!ForceRetryFailed` 且本地缓存命中未过期 `IsScanFailed == true` 哨兵 → 视为已记录失败并跳过（防持续坏文件每次全库扫描反复触发解码）；
  - 若 `ComputeAlbumGain == false`：文件已有内嵌 `TrackGain` 标签 **或** 本地缓存未过期且含 `TrackGain` → 直接跳过（`SkippedCount++`）；
  - 若 `ComputeAlbumGain == true`：组内**所有**存在且非未变动失败哨兵的文件均已各自具备内嵌 `TrackGain + AlbumGain` 标签，或本地缓存未过期且均含 `TrackGain + AlbumGain` → 整组直接跳过；若组内缺任一首健康文件的 `AlbumGain`，则对组内非失败哨兵文件计算门控块；
  - **组内部分文件解码失败**：单曲解码失败写 `IsScanFailed = true` 哨兵并记 `FailedCount++`，**不中断且不拖累同组其余健康曲目**——其余成功解码曲目正常合并门控块产出 `AlbumGain / AlbumPeak` 与各自 `TrackGain / TrackPeak` 并落盘。
- **并发与实时音频保护**：
  - 单一后台消费循环处理排队请求，组内解码并发度上限 `Math.Clamp(Environment.ProcessorCount / 2, 1, 4)`；工作线程调用 `Thread.CurrentThread.Priority = ThreadPriority.BelowNormal`（执行完还原），防止扫描全库时与 WASAPI Exclusive / ASIO 高优先级音频回调抢 CPU；
  - 增量落盘：每完成 1 组专辑（或单曲批次每 10 首）原子写一次 `replaygain-cache.json`，并在每完成一首/一组时按路径触发 `TrackDataUpdated`；点击「取消扫描」或应用退出时立即中止未开始文件并把已完成条目最终原子落盘。

---

## 7. ViewModel 与 WPF 界面设计

### 7.1 `PlayerViewModel.ReplayGain.cs`（新建 partial，`PlayerViewModel.cs` 保持 `< 520 LOC`）

`PlayerViewModel` 构造器末尾新增可选第 6 参数 `IReplayGainService? replayGainService = null`（100% 兼容既有单测与冻结 WinUI 壳）：

- **初始化与单一事实源消费**：
  - 在 `Initialize()` 中调用 `LoadReplayGainSettings(settings)`，同步构造 `ReplayGainConfig` 并推送给 `_replayGainService.UpdateConfig(...)`，不额外写盘；触发惰性 `_replayGainService.EnsureCacheLoadedAsync()`（后台缓存加载完成后若当前已有断点续播链，由 `ReplayGainService` 触发刷新通知播放链并同步上报 UI 状态）；
  - `PlayerViewModel` 订阅 `_replayGainService.ActivePlaybackStateChanged`（经捕获的 UI `SynchronizationContext` 封送）与 `ConfigChanged` / `ScanStateChanged`，**绝不在 UI 线程调用 `ResolveTrackData` 或触碰磁盘 IO**；在 `HandleTrackChanged(null)` 时清空状态，在单元测试仅 mock `IPlaybackService` 未接入 `NAudioPlaybackService` 的场景下直接由测试驱动 `ActivePlaybackStateChanged`（或读取 `CurrentPlaybackState`）即可独立验证全部文案与属性绑定。
- **公开只读状态属性（全中文、仅在有响度数据时展示）**：
  - `bool IsReplayGainEnabled`：响度均衡是否开启；
  - `bool IsReplayGainActiveForCurrentTrack`：当前曲目是否命中了有效响度数据（`resolution.IsEnabled && resolution.HasGainData`）；
  - `bool ShowReplayGainStatus`：`IsReplayGainEnabled && CurrentTrack is not null && IsReplayGainActiveForCurrentTrack`（决定 `TrackInfoView` 展开态状态行显隐；**关闭或当前曲目无响度数据时一律隐藏，不显示“未扫描”等信息**）；
  - `string ReplayGainStatusText`（展开封面态展示）：
    - 未启用、无当前曲目或当前曲目无响度数据：`""`
    - 命中数据（专辑模式）：`$"响度均衡 · 专辑 {appliedDb:+0.0;-0.0;0.0} dB"`
    - 命中数据（单曲模式）：`$"响度均衡 · 单曲 {appliedDb:+0.0;-0.0;0.0} dB"`
  - `string? ReplayGainDetailToolTip`（展开态与折叠态悬停详情，多行清晰中文；无响度数据或关闭时返回 `null`）：
    - 示例：
      ```text
      响度均衡：专辑模式（生效 -6.2 dB）
      数据来源：本地扫描缓存（或 音频文件标签）
      原始增益：-6.2 dB · 真峰值：0.982（未触发防削波）
      ```
      （若为自动模式且因缺专辑增益回退单曲，首行注明 `响度均衡：单曲模式（缺专辑增益已回退，生效 -6.2 dB）`；若触发了防削波，末行注明 `已限幅防削波`；若前置增益非 0，列出 `前置增益：+2.0 dB`。）
  - `CollapsedSubtitleText` 扩展：仅当 `ShowReplayGainStatus == true` 时，在原有 `{artist} · {sampleRate}` 末尾紧凑拼接 `$"响度 {appliedDb:+0.0;-0.0;0.0} dB"`；无响度数据时保持原样，不拼接任何后缀。
- **后台扫描状态暴露（供设置弹窗、音乐库底部与歌单底部统一绑定）**：
  - `bool IsReplayGainScanning`
  - `bool HasReplayGainScanBanner`（扫描中，或刚完成/刚取消后的 5 秒摘要展示期）
  - `double ReplayGainScanProgressPercent`（`0~100`）
  - `string ReplayGainScanBannerText`（扫描中：`正在扫描响度 12 / 120 · <曲名>`；完成后：`响度扫描完成：新增 42 首，跳过 18 首`；取消后：`已取消响度扫描（已保存 12 首）`；有失败时追加 `，失败 N 首`）
  - `CancelReplayGainScanCommand`（一键取消扫描）

### 7.2 `Views/Controls/TrackInfoView.xaml`

- **展开态**：在现有采样率 `Grid`（`SampleRateText` + `CollapseCoverButton`）正下方新增一行轻量居中文本（仅当 `ShowReplayGainStatus == true` 时可见）：
  ```xml
  <TextBlock x:Name="ReplayGainStatusTextBlock"
             Text="{Binding ReplayGainStatusText}"
             ToolTip="{Binding ReplayGainDetailToolTip}"
             Foreground="{StaticResource ForegroundSecondary}"
             HorizontalAlignment="Center"
             TextAlignment="Center"
             TextTrimming="CharacterEllipsis"
             Margin="16,0,16,2"
             FontSize="11"
             Visibility="{Binding ShowReplayGainStatus, Converter={StaticResource BoolToVisibility}}"/>
  ```
  - 与 `TrackInfoView` 现有外层两行布局完全兼容（`ExpandedHeaderScroll` 内自动计算高度，绝不挤裁底部 `120px` 频谱或破坏歌词垂直居中，且保持 `UseLayoutRounding="True"` 像素对齐）。
- **收起态**：`CollapsedSubtitleText` 的 `TextBlock` 增加 `ToolTip="{Binding ReplayGainDetailToolTip}"`（无 ReplayGain 时 ToolTip 为 `null`，WPF 自动不弹空框）。

### 7.3 `Views/Dialogs/SettingsDialog.xaml` + `SettingsDialog.ReplayGain.cs`

- 在 `SettingsDialog.xaml` 中「音频输出」与「音乐库」之间（或「音频可视化」上方——**设计决定：放在「音频输出」紧下方**，因为同属音频播放与听感配置，视觉路径最连贯）新增「响度均衡」分组卡片：
  1. **模式下拉**（`ReplayGainModeComboBox`）：`关闭` / `自动（专辑/单曲智能切换）` / `单曲模式` / `专辑模式`；下方配一行动态斜体说明（`ReplayGainModeHintText`），随下拉选项切换解释当前模式行为；
  2. **防削波复选框**（`ReplayGainPreventClippingCheckBox`）：`防止削波失真（按真峰值自动限幅）`；
  3. **两个前置增益滑块**（范围 `-12` ~ `+12`，`TickFrequency="0.5"`，`IsSnapToTickEnabled="True"`，右侧 `48px` 等宽读数如 `+0.0 dB` / `-4.0 dB`）：
     - `有响度数据时`（`ReplayGainPreampWithSlider`）
     - `无响度数据时`（`ReplayGainPreampWithoutSlider`）
  4. **分隔线 + 本地响度扫描与缓存区**：
     - 状态行：`已缓存 N 首曲目`（扫描中切换为进度文案 + `4px` 深紫圆角 `ProgressBar`；完成/取消后展示当次摘要 + 缓存总数）；
     - 按钮组（右对齐）：
       - `扫描音乐库`（扫描中文字自动切换为 `取消扫描`）：数据源直接取已加载的 `LibraryViewModel.Albums` 内存分组快照（经 `SettingsDialog.Show` 可选委托或服务解析传入），按下时依次守卫：
         1. 若用户在下方「音乐库」卡片刚刚增删了文件夹草稿但尚未点「保存」（`HasLibraryFoldersChanged()`）→ 给出明确内联/弹窗提示 `音乐库文件夹有未保存的改动，请先点击「保存」后再扫描音乐库`（防止扫描未保存草稿并在点取消后留下孤立缓存）；
         2. 若已保存音乐库无任何目录（`!HasLibraryRoots`）→ 提示 `请先在下方添加音乐库文件夹并保存`；
         3. 若音乐库当前正在进行目录扫描（`IsLibraryScanning`）→ 提示 `音乐库正在刷新中，请稍候再试`；
         4. 若快照中曲目为空 → 提示 `当前音乐库中暂无可扫描的音频文件`；
         5. 否则按 §6.4 规则构造扫描请求（自动跳过 `album.IsUnknown` 的 `AlbumGain` 计算）并入队后台扫描；
       - `清空缓存`（扫描中禁用；点击经 `ConfirmDialog` 确认后清空 `replaygain-cache.json` 并立即刷新缓存计数与播放链）。
- **保存/取消与扫描的边界纪律（明确声明）**：
  - 模式、防削波、两档前置增益严格走「草稿态 → 点保存统一写 `settings.json` 并立即无锁下发至播放链；点取消丢弃改动」；
  - 「扫描音乐库 / 取消扫描 / 清空缓存」作用于独立本地缓存文件，触发后即时运行，**关闭设置弹窗不中断正在进行的后台扫描**，重新打开设置弹窗会继续显示实时进度；
  - `SettingsDialog` 关闭时（`OnClosed`）解绑 `IReplayGainService.ScanStateChanged` 防窗口内存泄漏；
  - 全部代码收口在新建 partial 文件 **`Views/Dialogs/SettingsDialog.ReplayGain.cs`**，`SettingsDialog.xaml.cs` 仅增加 ~12 行接线（仍 `< 565 LOC < 600`）。

### 7.4 全场景右键扫描入口与非阻塞底部进度条

1. **音乐库右键（`Views/Controls/LibraryView.xaml` + 新建 `LibraryView.ReplayGainMenu.cs`）**：
   - 在已有的 7 处 `DarkContextMenuStyle` 右键菜单末尾追加 `<Separator Style="{StaticResource DarkMenuSeparatorStyle}"/>` + 对应菜单项：
     - 专辑瓷砖 / 专辑详情头部 / 搜索结果专辑：`扫描专辑响度` → 按该 `LibraryAlbum.Tracks` 发起单专辑扫描（`ComputeAlbumGain = true`）；
     - 艺术家列表 / 搜索结果艺术家：`扫描艺术家响度` → 按该 `LibraryArtist.Albums` 拆组发起批量专辑扫描；
     - 专辑曲目行 / 搜索结果单曲：`扫描曲目响度` → 仅扫描该单曲（`ComputeAlbumGain = false`）。
   - **安全复用 Phase 38 修复纪律**：`DarkContextMenuStyle` 已改为在 `<Style.Resources>` 声明隐式 `MenuItem` / `Separator` 样式，绝不使用 `ItemContainerStyle`，确保全部右键菜单零 BAML/Separator 异常。
2. **歌单右键（`Views/Controls/PlaylistView.xaml` + `PlaylistView.ContextMenu.cs`）**：
   - 曲目行右键菜单末尾追加分隔线 + `扫描响度`：复用 `CollectTracksForQueueMenu` 收集单选/多选曲目，按 `LibraryIdentity.AlbumOf` 对 `Album` 非空且 `Count >= 2` 的分组启用 `ComputeAlbumGain = true`，其余单曲 `ComputeAlbumGain = false`，入队后台扫描。
3. **侧栏歌单右键（`Views/Controls/PlaylistsSidebarView.xaml(.cs)`）**：
   - 歌单列表项模板根 `Grid`（加 `Background="Transparent"` 拉满整行命中区）绑定 `DarkContextMenuStyle` 右键菜单：`扫描歌单响度`（若该歌单 `Queue.Count == 0` 则无操作），按同上专辑归组规则入队扫描整份歌单。
4. **内容区轻量扫描状态条（`LibraryView.xaml` + `PlaylistView.xaml`）**：
   - `LibraryView.xaml` 的底部 `Row 2` 改为两列 `Grid`：左侧保持原有音乐库 `StatusText`，右侧仅在 `Player.HasReplayGainScanBanner == true` 时显示紧凑响度扫描文案 + 轻量「取消」文字按钮（仅扫描中可见）；
   - `PlaylistView.xaml` 新增 `Row 2`（`Height="Auto"`），仅在 `Player.HasReplayGainScanBanner == true` 时显示同风格紧凑扫描状态条与「取消」按钮，空闲时 `Collapsed`（0 像素占用）。

---

## 8. 模块清单与耦合/行数预算

| 层 / 文件 | 操作 | 职责 | 预计 LOC |
|---|---|---|---|
| `D-player.Core/Models/ReplayGainModels.cs` | 新建 | `ReplayGainMode`、`ReplayGainModes`、`ReplayGainDataSource`、`ReplayGainConfig`、`ReplayGainTrackData`、`ReplayGainResolution`、`ReplayGainCacheEntry`、`ReplayGainCacheDocument`、扫描请求/进度快照模型 | ~210 |
| `D-player.Core/Services/ReplayGain/EbuR128Analyzer.cs` | 新建 | 纯 C# `ITU-R BS.1770-5` K-weighting（任意采样率 `double` 状态）+ 400 ms 双门控综合响度 + 4× 过采样 True Peak FIR | ~320 |
| `D-player.Core/Services/ReplayGain/ReplayGainTagReader.cs` | 新建 | `ATL.Track` ReplayGain / R128 标签只读解析器与字段级合并逻辑 | ~150 |
| `D-player.Core/Services/ReplayGain/ReplayGainCalculator.cs` | 新建 | 增益模式分派、回退、双 Preamp、True Peak 防削波与线性缩放 helper（`ApplyConstant` / `ApplyRamp`） | ~140 |
| `D-player.Core/Services/ReplayGain/JsonReplayGainCache.cs` | 新建 | `IReplayGainCache` 与 `replaygain-cache.json` 原子读写 + 失效校验 | ~170 |
| `D-player.Core/Services/ReplayGain/ReplayGainService.cs` | 新建 | `IReplayGainService` 实现：配置、解析、上下文暂存、后台低优先级有界并发扫描与退出清理 | ~380 |
| `D-player.Core/Services/DPlayerJsonContext.cs` | 修改 | 注册 `ReplayGainCacheDocument` / `ReplayGainCacheEntry` | ~22 |
| `D-player.Core/Configuration/AppSettings.cs` | 修改 | 追加 4 个 ReplayGain 字段 | ~108 |
| `D-player.Core/Services/GaplessSampleProvider.cs` | 修改 | 槽位绑定 `ReplayGainTrackData` / `PreferAlbumGain` / `TargetLinearGain`、采样边界精确切增益与 10 ms 无锁斜坡 | ~420 |
| `D-player.Core/Services/NAudioPlaybackService.cs` / `.Gapless.cs` / `.OutputSwitching.cs` | 修改 | 可选注入 `IReplayGainService?`，入口同步消费上下文、后台解析曲目数据、热切继承与事件订阅 | 均 `< 580` |
| `D-player.Core/ViewModels/ReplayGainContextHelper.cs` | 新建 | 自动模式上下文判定与歌单/曲目专辑归组扫描请求构造 | ~110 |
| `D-player.Core/ViewModels/PlayerViewModel.ReplayGain.cs` | 新建 | 中文状态文案、ToolTip、设置同步、折叠副标题集成与扫描进度条属性 | ~260 |
| `D-player.Core/ViewModels/PlaylistViewModel.cs` / `.Gapless.cs` / `PlaylistsViewModel.UpNext*.cs` / `MainViewModel.cs` | 修改 | 6 处上下文登记、Shuffle 联动、`CleanupAsync` 排空 | 均 `< 600` |
| `D-player.Core/Extensions/ServiceCollectionExtensions.cs` | 修改 | 注册 `IReplayGainCache` / `IReplayGainService` 及工厂可选注入 | ~100 |
| `Views/Controls/TrackInfoView.xaml` | 修改 | 展开态中文状态行 + 折叠态 ToolTip | ~415 |
| `Views/Dialogs/SettingsDialog.xaml` + `SettingsDialog.ReplayGain.cs` | 修改/新建 | 「响度均衡」卡片 XAML 与独立 partial 逻辑 | `.xaml.cs < 565`, partial ~230 |
| `Views/Controls/LibraryView.xaml` + `LibraryView.ReplayGainMenu.cs` | 修改/新建 | 右键扫描菜单 + 底部扫描状态栏 | `.xaml.cs < 535`, partial ~100 |
| `Views/Controls/PlaylistView.xaml` + `PlaylistView.ContextMenu.cs` | 修改 | 右键「扫描响度」+ 底部临时进度条 | `.xaml.cs < 575`, context ~120 |
| `Views/Controls/PlaylistsSidebarView.xaml(.cs)` | 修改 | 歌单右键「扫描歌单响度」 | `< 260` |

---

## 9. 测试与验收计划

1. **核心算法与边界单元测试（`Tests/Services/ReplayGain/`）**：
   - `EbuR128AnalyzerTests`：
     - **EBU Tech 3341 合规向量**：双声道 48 kHz `-20 dBFS`（997 Hz）正弦波综合响度落入 `-20.00 ± 0.05 LUFS`；双声道满幅 1 kHz 正弦波与单声道 `-3.01 LUFS` 验证；
     - **多采样率一致性**：同一 1 kHz 正弦波在 `44100 / 48000 / 88200 / 96000 / 192000 Hz` 下综合响度误差 `<= 0.05 LU`；
     - **双门控行为**：前半静音 + 后半 `-18 LUFS` 信号不被静音拉偏；全静音与 `< 400 ms` 极短脉冲不产 NaN/`-∞`；
     - **4× True Peak 验证**：构造 48 kHz 采样点峰值仅 `0.7071`（`cos(π/4)` 相位偏移）的 `12 kHz` 正弦波，验证 True Peak 准确检出 `≈ 1.000`（显著高于 Sample Peak `0.7071`）；
     - **专辑合并门控**：一首大声曲 + 一首轻柔曲的专辑综合响度偏向能量占比高者，且 `AlbumPeak == max(TrackPeak)`；
     - **多声道权重**：5.1 中 LFE 声道权重为 `0.0`（纯 LFE 信号不贡献响度），Ls/Rs 环绕声道 `+1.5 dB`（`1.41`）权重精确生效。
   - `ReplayGainTagReaderTests`：
     - 标准 `REPLAYGAIN_TRACK_GAIN / ALBUM_GAIN / PEAK` 解析（正负号、大小写、`dB` 后缀、无效值容错、`TXXX:` 前缀）、`R128_*` Q7.8 换算至 `-18 LUFS`、文件标签优先 + 字段级缓存补齐验证、真实 `ATL.Track` 构造样本端到端读取。
   - `ReplayGainCalculatorTests`：
     - 四种模式 × 有/无标签 × 缺专辑回退 × 双 Preamp × 防削波开/关（含 `peak > 1.0` 削波保护）× 安全上下限 × `|dB| < 0.005` 透明旁路全覆盖。
   - `JsonReplayGainCacheTests` + `JsonContractParityTests`：
     - 读写往返、路径大小写归一化、`(FileSizeBytes, LastWriteTimeUtcTicks)` 变更失效、损坏 JSON 容错、反射/源生成逐字节一致性。
   - `ReplayGainServiceTests`：
     - 后台扫描（单曲/专辑/重复跳过/中途取消保底落盘/文件缺失容错/二次入队排队/清空缓存通知）。
2. **无缝播放与 ViewModel 集成测试**：
   - `GaplessReplayGainTests`：
     - 验证 `GaplessSampleProvider` 在单次 `Read(buffer)` 跨曲切槽瞬间，前半段样本精确乘曲目 A 增益、后半段样本精确乘曲目 B 增益（0 采样错位）；
     - 验证同曲播放途中更新配置执行 ~10 ms 线性斜坡平滑（无跳变断崖）；关闭或 `0 dB` 时样本位逐字不变（透明旁路）；
     - 验证 `Auto` 模式下「专辑连播 → 插队曲 → 回落专辑」与「曲中切 Shuffle」上下文切换精确。
   - `PlayerViewModelReplayGainTests`：
     - 验证中文展开态文案、收起态副标题拼接、详细 ToolTip 文案、设置同步与扫描命中当前曲目即时刷新。
3. **四道门禁 + 耦合审计 + 实机 WPF UIA 走查**：
   - `tools/verify-gates.ps1 -Full -Audio`（门禁 1/2/3 + 全部真实音频测试 0 警告 0 失败）；
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1`（`M2=0 / M3=0 / M4=25 / M5 零新增 >600 / M6=none`）；
   - 真实编译 WPF 进程实机走查：全库/专辑/歌单右键扫描、关闭设置弹窗后台继续扫描与取消、展开/折叠封面中文状态及 ToolTip、热切输出设备/模式保持响度生效、全部右键菜单（含 `Separator`）零崩溃，结束前逐字节 SHA-256 还原 `%LocalAppData%\D-player\` 真实用户数据并清理临时缓存。

---

## 10. 设计中已确认的默认决定与留给实现阶段的事项

### 本设计中已做出的默认决定（请审阅时一并核对）
1. **默认开关与双前置增益**：`ReplayGainMode` 默认为 `Off`（不突然改变老用户既有音量习惯），两档前置增益（有/无响度数据时）默认均为 `0.0 dB`，防削波默认 `true`。
2. **设置弹窗卡片位置**：放在「音频输出」卡片正下方、「音乐库」上方，与音频链路设置集中排布。
3. **设置窗内「扫描/清空缓存」即时性**：模式/防削波/前置增益走「保存生效、取消丢弃」；但「扫描音乐库 / 取消扫描 / 清空缓存」点击即生效（清空前弹确认框），因为后台扫描本身独立于设置弹窗生命周期。
4. **单曲扫描与未知专辑/坏文件保护**：
   - 音乐库「未知专辑」（`album.IsUnknown == true`，无 `Album` 标签散歌合集）严格降级为单曲扫描不写假 `AlbumGain`；有名单曲 Single 专辑（1 曲）同步写入 `AlbumGain = TrackGain` 避免无谓回退提示；
   - 单独右键某曲「扫描曲目响度」仅刷新 `TrackGain / TrackPeak`，保留原有有效 `AlbumGain`；
   - 专辑组内个别损坏文件写入 `IsScanFailed = true` 失败哨兵（带大小/时间戳校验，不计入有效缓存数），既不拖累同专辑健康曲目产出 `AlbumGain`，也防止后续全库扫描反复重解整张专辑。
5. **同曲中途变增益 10 ms 平滑斜坡**：改设置、切 Shuffle 或后台扫完当前曲目时用约 10 ms 线性斜坡平滑过渡防爆音；而曲尾无缝切槽直接从第 0 采样切换新增益保采样边界精确。
6. **扫描解码与并发保护**：离线扫描专用解码器优先请求 `MediaFoundationReader` 浮点输出（失败回退默认 PCM）保障有损格式超 `0 dBFS` 真峰值准确，实时播放 `MediaFoundationAudioSource` 零改动；后台扫描并发度上限设为 `Math.Clamp(Environment.ProcessorCount / 2, 1, 4)` 且工作线程降为 `BelowNormal` 优先级，保护正在播放的独占/ASIO 音频流不断流。
7. **设置窗目录草稿守卫与单一事实源**：设置弹窗「扫描音乐库」直接消费 `LibraryViewModel.Albums` 分组快照，若下方音乐库目录草稿尚未保存则先提示保存再扫；`NAudioPlaybackService` 向 `IReplayGainService` 上报活跃播放槽状态作为单一事实源，保证 UI 状态与音频线程 DSP 100% 一致且 UI 线程零磁盘 IO。

### 留给实现阶段决定的细节
- `SettingsDialog.xaml` 高度与滚动区微调（保持现有 `ScrollViewer` 自适应体验）；
- `EbuR128Analyzer` 内部 48-tap 4 相 FIR 系数存储格式（平铺 `double[4][12]` 或展开常量数组）与循环展开细节；
- 扫描完成摘要横幅在音乐库/歌单底部的精确消失延时（建议 5 秒左右，扫描再次开始时立即覆盖）。
