# D-player 耦合分析与重构备忘

> 创建日期：2026-06-06 · 更新日期：2026-12-18 · 分支：`master` · 当前：**Phase 33 音乐库多碟专辑统一归并与详情页分碟展示（Core + WPF，实现与验收完成 2026-12-18）**。验收与实机 GUI 证据边界见 [PHASE33-ACCEPTANCE.md](./PHASE33-ACCEPTANCE.md)，上一阶段 Phase 32 验收见 [PHASE32-ACCEPTANCE.md](./PHASE32-ACCEPTANCE.md)，Phase 31（含 31.1 / 31.2）验收见 [PHASE31-ACCEPTANCE.md](./PHASE31-ACCEPTANCE.md)，Phase 30 验收见 [PHASE30-ACCEPTANCE.md](./PHASE30-ACCEPTANCE.md)，改前/改后性能读数见 [PHASE30-AUDIO-BASELINE.md](./PHASE30-AUDIO-BASELINE.md) / [PHASE30-AUDIO-AFTER.md](./PHASE30-AUDIO-AFTER.md)。Phase 29 验收见 [PHASE29-ACCEPTANCE.md](./PHASE29-ACCEPTANCE.md)。**2026-11-02 路线决策：WinUI 壳开发搁置（Phase 23 是最后一个 WinUI 功能阶段），后续功能开发在 Core/WPF；Avalonia 全量重构仅保留为未来可能（未排期）。** Phase 28 升级验收见 [PHASE28-ACCEPTANCE.md](./PHASE28-ACCEPTANCE.md)；Phase 27 多碟归并验收见 [PHASE27-ACCEPTANCE.md](./PHASE27-ACCEPTANCE.md)；Phase 26 的验收与证据边界见 [PHASE26-ACCEPTANCE.md](./PHASE26-ACCEPTANCE.md)；Phase 25 搜索/监听验收与库视图历史见 [PHASE25-ACCEPTANCE.md](./PHASE25-ACCEPTANCE.md) / [PHASE24-ACCEPTANCE.md](./PHASE24-ACCEPTANCE.md)；频谱/EQ 的平台级缩放撕裂与证据边界见 [PHASE23-ACCEPTANCE.md](./PHASE23-ACCEPTANCE.md)，不得把它误记为布局缺陷。历史验收见 [Phase 21](./PHASE21-ACCEPTANCE.md) / [Phase 22](./PHASE22-ACCEPTANCE.md)，Phase 20 续投决策见 [对比材料](./PHASE20-COMPARISON.md)。
>
> **本文档的用途：** 不是行动清单，是**风险登记册**。Phase 2 偿还债 #2；Phase 3 偿还债 #3/#4 + 完成 VM 拆分 + View 去硬转型；Phase 4 加入队列持久化（无新还债，仅功能增量 + 2 个 WPF 隐式契约）；Phase 5 加入拖拽支持 + 偿还旧债 #5（in-flight RemoveTrack 重入），新增 5 个 WPF 隐式契约；Phase 6 加入多命名歌单 + xUnit 骨架 + debt #1 部分偿还；Phase 7 完成 debt #1 完整偿还（VM 层无 WPF 类型）；Phase 8 建立 ViewModel 单元测试体系；Phase 9 sidebar 歌单拖拽重排；Phase 10 文件夹绑定歌单 + AudioConstants 层级修正；Phase 11 设置对话框；Phase 12 UI 重构 + 全局 Shuffle/Repeat + TrackInfoView；Phase 13 音频可视化（SampleAggregator FFT + SpectrumView，无新架构债，仅新增跨线程封送等隐式契约）；Phase 14 均衡器（EqualizerSampleProvider 10 段图形 EQ 中间件 + EqualizerDialog，无新架构债，仅给 IPlaybackService 加 1 属性、 0 新 DI 服务、 0 新 ViewModel，新增线程安全/Nyquist 旁路/ComboBox 首项自选等隐式契约）。所有技术债已清零。详见 §6。Phase 15 耦合健康度审计完成：结论为耦合低/健康、无需解耦（详见[审计报告](./superpowers/specs/2026-09-12-d-player-phase15-coupling-audit-report.md)）。Phase 16 图标矢量化（emoji/字形图标 → `Themes/Icons.xaml` 统一描边矢量 Geometry 集，转换器返回 Geometry，▶ 标记 TextBlock→Path；纯表现层，0 新依赖）。Phase 17 UI 深度深色定制（无边框 WindowChrome + 自绘 TitleBar 应用于主窗与 3 个对话框、ComboBox/CheckBox/ScrollBar/ToolTip/ContextMenu 深色隐式样式；纯表现层，0 新依赖）。Phase 18 播放列表文件导入导出（新增 `Services/PlaylistFiles` 门面模块 + `IPlaylistFileService` 1 个新 Singleton DI 服务；两个 VM 各加 1 个依赖 + 可 await 公开方法；追加路径复用既有 `DropExternalFiles` 不加新元数据依赖；无新架构债，新增 7 条隐式契约，详见 §5）。Phase 19 依赖迁移（NAudio 收窄到 `NAudio.Core` + `NAudio.Wasapi`、输出经 `WasapiPlayerBuilder` 建链、测试栈迁到 xunit.v3 + 单一 MTP runner；**无新增架构债**，仅新增 1 条测试栈隐式契约，详见 §5）。Phase 20 WinUI 3 第二 UI 壳（共享层物理抽成 WPF-free 的 `D-player.Core` 类库；`IFileDialogService` 的实现与用户数据目录 `DPlayerDataPaths` 改由各壳注入；门禁改走 `D-player.slnf`；新建 `D-player.WinUI` 切片壳。**架构债仍是 0 项，但新增 9 条跨壳隐式契约**（Core 不得引 WPF / 两壳共用一份 VM-Service / 同一手势共用 Core 公开入口 / 数据目录由壳注入 / 每壳自注册自己的对话框 / 门禁走筛选器且 WinUI 刻意在外 / 仓库根级新工程必须进 glob 排除集 / Mica 依赖根背景 Transparent / 每壳各自 await `CleanupAsync` 且不同步 Dispose 容器），详见 §5 与 §7）。Phase 28 升级到 .NET 11（四工程 TFM 抬 net11.0、`CommunityToolkit.Mvvm` 钉 8.4.2；**纯升级：0 新服务 / 0 新 VM / 0 schema 改动 / 0 新依赖方向变化**，零行为变更意图；审计输入图——源文件集合与 `using DPlayer.*` 图——升级前后逐字节相同，详见 §1 与 [PHASE28-ACCEPTANCE.md](./PHASE28-ACCEPTANCE.md)）。Phase 29 非音频路径现代化（RootGates 回收、树查找 helper 合并、JsonFileStore/JSON 源生成、`LibraryScanResult` closed 与导航 union、OneShotCleanup、生命周期释放；**0 新服务 / 0 新 VM / 0 schema 改动 / 0 新依赖方向变化**，音频实时路径与 WinUI 壳零改动；验收完成 2026-11-12，详见 [PHASE29-ACCEPTANCE.md](./PHASE29-ACCEPTANCE.md)）。Phase 30 音频实时路径性能重写（频谱 FFT 离音频线程 + 重叠帧改用真实时域样本、EQ 无锁配置下发 + 单位增益频段跳过、`PlaybackChain` 装载/回调重构、`PeriodicTimer` 位置轮询、`tools/AudioBench` 可复现基线；**0 新 DI 服务 / 0 新 VM / 0 schema 改动 / 0 新依赖方向变化**，WinUI 壳与 WPF 视图零改动；音频线程 full-chain 7.885 → 2.031/2.028 ms/音频秒、稳态零产品分配；core + GUI 验收完成 2026-11-13，详见 [PHASE30-ACCEPTANCE.md](./PHASE30-ACCEPTANCE.md)）。Phase 31 音频输出设备切换（`WasapiAudioDeviceManager` 与 `WasapiAudioOutputFactory` 落地消费既有的 `IAudioDeviceManager` / `IAudioOutputFactory`，删除两份预留 Stub，**耦合审计 M6 未消费服务清零为 `none`**；`NAudioPlaybackService` 支持无输出待命/补挂/`SwitchOutputAsync` 热切与 `OutputDeviceError` 分离；`PlayerViewModel` 同步设备偏好与封送通知；WPF 主壳增底栏一键菜单/三档窄窗适配与设置下拉同步；WinUI 壳零改动、通过门禁 3 编译；core + 实机 GUI 验收完成 2026-12-15，详见 [PHASE31-ACCEPTANCE.md](./PHASE31-ACCEPTANCE.md)）。

---

## TL;DR

| 维度 | 评级 | 备注 |
|------|------|------|
| 整体耦合度 | **低** | Core 单向依赖、0 环、0 层级违规（Phase 15 审计基线保持）。Phase 24/25 新增库 VM、根扫描事务与 watcher，均通过接口接入；两壳仍只共用 Core。 |
| 是否需要立即重构 | ✅ 无 | Phase 15 裁决仍成立；PlaylistViewModel / PlaylistsViewModel 超过 600 行但单职责 cohesive，作为观察项不拆分；库 VM 已按 Scanning / Search 拆分 partial。 |
| 已识别"待还的债" | 0 项剩余（#1/#2/#3/#4/#5 ✅ 全部已偿） | 见 §3 |
| 已识别"过度抽象" | **0 项（已清零）** | 见 §4（原 `IAudioDeviceManager` / `IAudioOutputFactory` 两项预留已于 Phase 31 消费，M6=`none`） |

---

## 1. 当前架构为什么是健康的

✅ DI 容器集中注册（`D-player.Core/Extensions/ServiceCollectionExtensions.cs` 的 `AddDPlayerCore(IConfiguration, DPlayerDataPaths)`，Phase 20 前叫 `Extensions/ServiceCollectionExtensions.cs` 的 `AddDPlayerServices`），无 Service Locator 反模式；UI 专属服务（`IFileDialogService`）刻意**不在**这张表里，由各壳自己注册
✅ 依赖方向正确：`View → VM → Service → Model`，Service 从不反向引用 VM/UI
✅ 所有跨边界依赖**都走接口**：`IPlaybackService` / `IFileDialogService` / `ISettingsPersistence`
✅ 无 `static` 单例、无全局可变状态
✅ Layer 边界清晰（`Models/` / `Services/` / `ViewModels/` / `Views/` 物理隔离）
✅ Phase 2 新增（`PlaylistView` / Phase 2 命令 / 推进算法）全部沿用既有模式，未引入新抽象层
✅ Phase 3 拆分：MainViewModel 收敛为 Strict Facade（Phase 3 时 44 行；Phase 24/25 后随库与生命周期增长，现约 354 行）；PlayerVM/PlaylistVM 互不持引用，仅共享 IPlaybackService Singleton；View 跨域命令用 RelativeSource AncestorType=Window 跨级绑定
✅ Phase 4 队列持久化沿用相同模式：`IQueuePersistence` 接口 + `JsonQueuePersistence` 实现 + Singleton 注册（Phase 6 起由 `IPlaylistService` / `JsonPlaylistService` 取代）；与 `JsonSettingsPersistence` 文件隔离、锁隔离；无 VM 间耦合
✅ Phase 5 拖拽功能完全在 PlaylistVM 域内：DragDrop 事件 / 命中测试 / 文件过滤 / Adorner 绘制全在 View 层；VM 仅暴露 2 个纯数据 RelayCommand（`DropExternalFiles(paths)` / `MoveTracks(args)`），无 `DataObject` / `DragEventArgs` / `AdornerLayer` 渗透；MainViewModel Facade 在 Phase 5 时仍为 44 行
✅ Phase 10 文件夹绑定歌单：`ILibraryScannerService` + `ILibraryCache` 接口 + 实现注入 PlaylistsViewModel；`AudioConstants` 从 View 层提取到 Models 层消除层级违规；启动后台自动增量同步
✅ Phase 13 音频可视化：`SampleAggregator` 作为 `ISampleProvider` 透明中间件插入播放链，`IPlaybackService` 仅增 `SpectrumDataAvailable` 事件 + `SpectrumConfig` 属性；VM 层零新依赖（PlayerViewModel 已持有 IPlaybackService）；SpectrumView 纯 code-behind 绘制不进 VM —— 印证“加可视化不触碰核心架构”的判断
✅ Phase 14 均衡器：`EqualizerSampleProvider` 同样作为 `ISampleProvider` 透明中间件插入播放链（在 SampleAggregator 之前），`IPlaybackService` 仅增 `EqualizerConfig` 1 个属性（镜像 `SpectrumConfig`）；**0 新 DI 服务**（EQ provider 在 `NAudioPlaybackService.LoadAsync` 内按曲创建，同 `SampleAggregator`）、**0 新 ViewModel**（方案 A：`EqualizerDialog` 直写 `IPlaybackService` + `ISettingsPersistence`，PlayerViewModel 仅持 `EqualizerEnabled` 供按钮高亮）—— 同 Phase 13 印证“加功能不触碰核心架构”的判断
✅ Phase 16 图标矢量化：`Themes/Icons.xaml` 资源字典 + 转换器签名 string→Geometry + ▶ 标记 TextBlock→Path；View 层局部重构，VM 层零新依赖（反而移除 `VolumeIcon`），App.xaml 仅多合并一个字典
✅ Phase 17 UI 深度深色定制：`Views/Controls/TitleBar` 新 UserControl + 4 个 Window 的 WindowChrome 配置 + Controls.xaml 深色模板扩充；0 新 DI 服务、0 新 ViewModel、0 业务逻辑变更
✅ Phase 18 播放列表文件导入导出：新增 `Services/PlaylistFiles` 门面模块（`IPlaylistFileService` Singleton，无状态），依赖方向仍单向（VM → 服务 → Models；View → VM）；`PlaylistViewModel` / `PlaylistsViewModel` 各注入 1 个依赖、各暴露可 await 公开方法而非新命令；追加路径复用既有 `DropExternalFiles`（不为导入引入 `ILibraryScannerService`）；导入报告文案由 View 层 `PlaylistImportReportFormatter` 组装（四个入口共用），守住"VM 不拼展示文案"分层纪律（唯一例外：导出错误文案 VM 直传，单一分支、单一调用方，设计稿 §7.5）；后缀白名单单一来源（`PlaylistFileFormats.Extensions`，View 层 `DragDropExtensions` 只代理）

✅ Phase 19 依赖迁移：`NAudio` meta 包收窄为 `NAudio.Core` + `NAudio.Wasapi`、输出经 `WasapiPlayerBuilder` 建 `WasapiPlayer`（仍按 `IWavePlayer` 持有，契约一字未改）、测试栈迁到 xunit.v3 + 单一 MTP runner；0 新依赖方向变化
✅ Phase 20 抽出 `D-player.Core`：共享层（Models/Services/ViewModels/Configuration/Extensions）物理搬进类库，依赖方向**完全不变**（仍是 `View → VM → Service → Model`，壳 → Core），只是把"层边界"从目录约定升级成工程边界；两处真实 WPF 泄漏被清掉（`PlaylistViewModel.SortedView` 删除、`Win32FileDialogService` 搬回 WPF 壳）。第二壳 `D-player.WinUI` 只引用 Core，**不引用 WPF 壳**，两壳之间没有任何直接边 —— 这是"加一套 UI 而不引入新耦合"的结构前提。测试总数从 161 → 172 → **180** → **186** → **190**（2026-10-24 的 TrackEnded 修复 +4、传输按钮改绑 CurrentPlaylist +2；2026-11-02 EQ 仪器化测试 +4）→ **181**（2026-11-02 精简：删/并 9 条低价值用例、移除测试工程未用的 UseWPF；5 条真实音频集成以 `Category=AudioDevice` 单独跑，默认门禁 176）→ **228**（Phase 24 音乐库 +40：库 VM/分组/路径规范化/设置与队列 schema 往返 + 两个既有 VM 测试集扩充；2026-11-02 合辑分组修复 +1、断点续播封面恢复 +1、2026-11-03 设置保存修复 +3、库导航恢复 +2、启动显示门禁 +1；默认门禁 223 + 5 音频），逐阶段可核（Phase 20 各 Task 的增减见 §5 末尾与 PROJECT.md §3）

✅ Phase 24 音乐库（Core + WPF）：新增 **1 个 Core VM**（`LibraryViewModel`，Singleton）+ 2 个纯数据模型（`LibraryArtist` / `LibraryAlbum`）+ 1 个 internal 分组器（`LibraryGrouping`）+ 1 个静态规范化器（`LibraryPathNormalizer`）+ 1 个扫描结果 record（`LibraryScanResult`，经 `ILibraryScannerService.ScanFolderWithStatus` 扩展）。依赖方向仍单向：`LibraryViewModel → PlaylistsViewModel`（只调播放入口 `PlayLibraryTracksAsync`）、`LibraryViewModel → ISettingsPersistence / ILibraryScannerService / ILibraryCache / ITrackMetadataReader`；**没有任何反向边** —— `PlaylistsViewModel` 不知道 `LibraryViewModel` 存在，`PlaylistViewModel` 一如既往只认 `IPlaybackService`。库播放队列是 `PlaylistsViewModel` 的私有字段 + `QueueState.LibraryPlayback` 独立字段，**不进入 `Playlists` 集合**，所以侧栏拖拽重排/重命名/删除的索引映射零改动。WPF 壳新增 `LibraryView` 与两个库导航样式，导航状态 `IsLibraryViewActive` 放在 `MainViewModel`（View 只消费，不保存页签）。WinUI 壳零改动，仍是"Core 公开面变化 → 必须过门禁 3"的验证对象

✅ Phase 25 搜索与实时监听（Core + WPF）：新增共享根扫描事务（`ILibraryRootScanner` / `LibraryRootScanner` / `LibraryScanLease`）、单 worker 调度器（`LibraryRefreshScheduler`）、惰性 watcher（`ILibraryWatcher` / `FileSystemLibraryWatcher`）与纯内存搜索（`LibraryIdentity` / `LibrarySearch`）；`LibraryViewModel` 拆为 `Scanning` / `Search` 两个 partial，`PlaylistsViewModel` 增加共享根扫描依赖与文件夹成员差分，`MainViewModel` 清理改为可等待排空。**依赖方向仍单向**：库/歌单都只依赖 Core 服务接口，`LibraryViewModel → PlaylistsViewModel` 仍只有播放入口；watcher 只在 WPF 壳显式启动，WinUI 解析 DI 不会访问文件系统。新增 0 个 NuGet 包、0 个新持久化 schema；测试总数 228 → **288（Phase 25 历史读数：283 默认实跑 + 5 音频；本次音频未跑；Phase 25 收尾前 287/282，交付后回归 +1）**；Phase 26 新增 11 条后为 299；Phase 27 新增 16 条后 315；Phase 29 新增 27 条后收尾为 **342 = 337 默认 + 5 音频**（Phase 29 初版验收 336，终审修复 +1 默认）。

✅ Phase 27 多碟专辑归并（Core）：`LibraryIdentity` 增加碟子文件夹识别（`Disc N / CD N / Disk N / 碟N / ディスクN`，大小写/空格/连字符不敏感、必须带数字）与 `DiscOrderOf`；`AlbumOf(Track)` 把匹配的父目录上提一层作专辑边界，`LibraryGrouping` 的专辑/艺术家两处排序链插入碟序。**0 新服务 / 0 新 VM / 0 schema 改动**：分组仍在运行时计算，缓存按文件存；搜索/导航/加入歌单全部经 `AlbumOf` 自动继承。旧导航快照里 `…\Disc 1` 的键不再匹配，`ResolveNavigation` 回落到专辑列表（既有路径）。乱命名碟文件夹与专辑标签变体（如 "Album (Disc 1)"）仍拆开，是明示的已知限制。验收完成 2026-11-11：合成库 18 首 10 项走查 + 主代理独立复核，见 PHASE27-ACCEPTANCE.md。
✅ Phase 29 非音频路径现代化（Core/WPF）：`RootGateRegistry` 引用计数回收根扫描闸门；壳侧四份 `FindAncestor` 合并为处理 `ContentElement` 的单一 helper；`JsonFileStore` 统一读/原子写并让 settings 也原子写；三个 Json 服务切到 `DPlayerJsonContext` 源生成元数据；`LibraryScanResult` 改 closed 层级、`LibraryNavigationSnapshot` 改 union；`OneShotCleanup` 统一三处关闭模板；37 处参数校验改 `ThrowIfNull`；音频/播放列表后缀、`SearchValues`、`GeneratedRegex`、primary constructor、非音频 `System.Threading.Lock` 与生命周期释放。**0 新服务 / 0 新 VM / 0 schema 改动 / 0 新依赖方向变化**；音频实时路径与 WinUI 壳零文件改动。验收完成 2026-11-12：门禁 1/2/3 0/0、默认 337 + 音频 5、合成库 GUI 走查、三份用户数据 SHA-256 还原；已知边界见 [PHASE29-ACCEPTANCE.md](./PHASE29-ACCEPTANCE.md)。
✅ Phase 30 音频实时路径性能重写（Core）：`SampleAggregator` 改 producer/consumer（音频线程只混音 + 写 SPSC 环 + 发信号，FFT/加窗/分桶/快照在 `DPlayer.SpectrumFft` 后台线程），重叠帧改用真实时域样本；`EqualizerSampleProvider` 删除音频线程 `lock`，改 `Volatile.Write` + `Interlocked.Exchange` 的不可变配置下发，并按 `SetPeakingEq` 复位语义跳过 0 dB 频段；`NAudioPlaybackService` 抽出 private `PlaybackChain`，`_loadGate` 串行化装载、重活在 `_chainGate` 外完成，`StopRequested` 改为每链标记；位置轮询改 `PeriodicTimer(33 ms)` + `_playSession` 代际。**0 新 DI 服务 / 0 新 VM / 0 schema 改动 / 0 新依赖方向变化**，WinUI 壳与 WPF 视图零文件改动。core + GUI 验收完成 2026-11-13：门禁 1/2/3 0/0、默认 363 + 音频 5、Core WPF-free / 抑制项 / 耦合审计零命中、发布与输出目录核对通过；GUI 走查 11 项（1 项 N/A、1 项限定通过）、三份用户 JSON 按字节还原；音频线程 full-chain 7.885 → 2.031/2.028 ms/音频秒、p99 0.337 → 0.031/0.033 ms；已知边界见 [PHASE30-ACCEPTANCE.md](./PHASE30-ACCEPTANCE.md)。
✅ Phase 31 音频输出设备切换（Core + WPF）：用 `WasapiAudioDeviceManager` 与 `WasapiAudioOutputFactory` 替换两份预留 Stub（`M6 = none` 清零，依赖仍单向：`PlayerViewModel → IAudioDeviceManager / IPlaybackService`、`NAudioPlaybackService → IAudioOutputFactory → IAudioDeviceManager`），`AppSettings` 启用 `PreferredDeviceId` + 新增 `PreferredDeviceName`（仍兼容缺失字段反序列化）；`NAudioPlaybackService` 支持无输出待命链、按需补挂与 `SwitchOutputAsync` 热切，`OutputDeviceError` 与 `PlaybackError` 分离；WPF 主壳增 `PlayerBar` 一键菜单/三档窄窗防重叠、`SettingsDialog` 设备下拉（离线保留、关窗后切流）与 `MainWindow` 弹窗提示；Phase 31.1 补充 `PlayerViewModel.VolumePercentText` / `AdjustVolumeByStep`、`Controls.xaml` 竖向 `Slider` 触发器以及 `PlayerBar` 窄窗 `< 685px` 悬停悬浮音量胶囊与滚轮步进；Phase 31.2 补充 `PlaylistView` 顶部工具栏双列防撞与宽窄双态自适应（0 新服务/0 新字段/569 LOC < 600）；WinUI 壳零改动并过门禁 3。验收完成 2026-12-15 / 12-16 / 12-17：门禁 1/2/3 0/0、默认 409 + 音频 5（总数 **414**）、实机 GUI 走查全通过、三份用户 JSON 按字节还原；已知边界见 [PHASE31-ACCEPTANCE.md](./PHASE31-ACCEPTANCE.md)。
✅ Phase 32 WASAPI Exclusive 独占音频输出模式（Core + WPF）：**0 新 DI 服务 / 0 新 VM / 0 新依赖方向变化 / `IPlaybackService` 维持 23 成员不变**；`IAudioDeviceManager` 统一承载 `(SelectedDeviceId, SelectedDeviceName, OutputMode)`；新增 `AudioOutputMode`、internal `ExclusiveWaveFormatNegotiator` + `ExclusiveSilenceGateWaveProvider`、internal `WasapiManagedWavePlayer`（独占细节完全收口在输出工厂侧，`NAudioPlaybackService` 零感知）；`PlayerViewModel` 拆出 `PlayerViewModel.Output.cs`（443 + 220 LOC 均 `< 600`）；`MainViewModel.RestoreLastPlayedAsync` 走 `LoadAsync(track, attachOutput: false)` 实现启动零抢锁；WinUI 壳零改动并过门禁 3。验收完成 2026-12-17：门禁 1/2/3 0/0、默认 436 + 音频 6（总数 **442**）、`M2=0 / M3=0 / M6=none`、实机 GUI 6 项全通、三份用户 JSON 按字节还原；详见 [PHASE32-ACCEPTANCE.md](./PHASE32-ACCEPTANCE.md)。
✅ Phase 33 音乐库多碟专辑统一归并与详情页分碟展示（Core + WPF）：**0 新 DI 服务 / 0 新 VM / 0 新依赖方向变化 / `D-player.Core` 保持 100% WPF-free**；`Track` 与 `LibraryCacheEntry` 末尾追加可选 `int? DiscNumber = null`，`JsonLibraryCache.LoadAsync` 按根目录检查 `"DiscNumber"` 属性键实现旧缓存一次性无感升级；`LibraryIdentity.NormalizeAlbumTitle` 剥离显式分碟后缀（含防误剥守卫）并提供三级 `DiscOrderOf`；`LibraryAlbum` 新增纯只读 `IsMultiDisc`；WPF `LibraryView` 以 `CollectionViewSource` + `LibraryAlbumTrackRow` + `ListBox.GroupStyle` 动态渲染 `Disc 1 / Disc 2`（`523 LOC < 600`）；WinUI 壳零改动并过门禁 3。验收完成 2026-12-18：门禁 1/2/3 0/0、默认 445 + 音频 6（总数 **451**）、`M2=0 / M3=0 / M6=none`、真实曲库实机 GUI 5 项全通、三份用户 JSON 按字节还原；详见 [PHASE33-ACCEPTANCE.md](./PHASE33-ACCEPTANCE.md)。

**结论：** Phase 14（均衡器）已落地，再次验证了“Phase 10 后继续加功能不会再触碰核心架构”的判断 —— EQ 功能仅给 `IPlaybackService` 加 1 个属性（`EqualizerConfig`），0 新 DI 服务，0 新 ViewModel，0 新债（与 Phase 13 频谱同构：透明 ISampleProvider 中间件 + 按曲在 LoadAsync 建链）。Phase 16/17 进一步验证：两阶段均为纯表现层（View/Themes 资源与控件），未触碰 VM/Service/Model 分层，0 新依赖、0 新债。

---

## 2. 依赖图（事实陈述）

| 消费方 | 依赖的抽象 | 依赖的具体类型 |
|--------|------------|----------------|
| `App`（WPF 壳 `App.xaml.cs`） | `MainViewModel`, `ISettingsPersistence` | `Views.MainWindow`, `ServiceProvider`, `DPlayerDataPaths`（`{ FolderName = "D-player" }`）, `LegacyDataMigration.MigrateIfNeeded(paths)`（启动一次性数据目录迁移，更名 UmaPlayer→D-player，**只属 WPF 壳**）, `Win32FileDialogService` 注册 |
| `D-player.WinUI/App`（Phase 20 第二壳） | `MainViewModel` | `DPlayerDataPaths`（`{ FolderName = "D-player-winui" }`）, `WinUiFileDialogService` 注册, `DPlayer.WinUI.MainWindow`；**刻意不同步 Dispose `ServiceProvider`** |
| `D-player.WinUI/MainWindow`（Phase 20） | `MainViewModel`（构造函数注入）, `PlaylistsViewModel.HandleDoubleClickPlay`, `PlaylistViewModel.PlayCurrentCommand`/`Queue`, `PlayerViewModel.*`, `MainViewModel.CleanupAsync` | `NavigationView` / `ListView` / `MicaBackdrop` / `AppWindow.Closing`；自己实现 `INotifyPropertyChanged` 供 `x:Bind` 投影；**不**引用 WPF 壳的任何类型 |
| `ServiceCollectionExtensions`（`D-player.Core/Extensions/`） | — | 共享服务实现（含 Phase 31 接通的 `WasapiAudioDeviceManager` Singleton + `WasapiAudioOutputFactory` Transient）+ `MainViewModel` + `PlaylistsViewModel` + `Func<Playlist, PlaylistVM>`（注册绑定）+ `ILibraryRootScanner` / `ILibraryWatcher` / `TimeProvider`（Phase 25）+ 由壳传入的 `DPlayerDataPaths`；**不注册 `IFileDialogService`**（Phase 20 起由各壳自行注册） |
| `MainViewModel` (Facade) | `PlayerViewModel`, `PlaylistsViewModel`, `LibraryViewModel`（Phase 24）, `IPlaybackService`, `IPlaylistService`, `ISettingsPersistence` | —（`LibraryPage` 用于 `ShowLibrary`）；Phase 24 起还持壳级导航状态 `IsLibraryViewActive`；Phase 25 清理先捕获 `LibraryNavigationSnapshot` 再排空库/歌单 |
| `LibraryViewModel` (Phase 24/25) | `ISettingsPersistence`, `ILibraryRootScanner`, `ILibraryCache`, `ITrackMetadataReader`, `PlaylistsViewModel`（**仅播放入口**）, `ILibraryWatcher`, `TimeProvider` | `Track`、`LibraryCacheEntry`、`LibraryArtist`/`LibraryAlbum`/`LibraryPage`/`LibraryNavigationSnapshot`、`LibraryIdentity`/`LibrarySearch`、internal `LibraryGrouping` / `LibraryRefreshScheduler`；不引用任何 WPF/壳类型 |
| `LibraryRootScanner` (Phase 25) | `ILibraryScannerService`, `ILibraryCache`, `ITrackMetadataReader` | 同根 `SemaphoreSlim`、差分/标签/fallback/原子保存；不依赖 VM/UI |
| `LibraryRefreshScheduler` (Phase 25) | `TimeProvider`, execute 回调 | 单 worker、每根时间窗、全刷优先、重试预算；不知道 ViewModel/播放器/WPF |
| `FileSystemLibraryWatcher` (Phase 25) | — | `FileSystemWatcher`；只在显式 `ReplaceRootsAsync` 后订阅，构造/DI 解析不访问文件系统 |
| `LibraryPathNormalizer` (Phase 24) | — | `Path.GetFullPath` / 分隔符裁剪；`NormalizeMany` 用 `OrdinalIgnoreCase` 去重（设置存档与库扫描共用同一规则） |
| `PlayerViewModel`（含 `PlayerViewModel.Output.cs`） | `IPlaybackService`, `ISettingsPersistence`, `IOptions<AppSettings>`, `IAudioDeviceManager?`（Phase 31 可选注入） | `AudioDeviceInfo`、`AudioOutputMode`、`AudioOutputModes`；同步设备与输出模式选择及热切（共用 `_deviceSelectVersion`）、将 `SelectedDeviceChanged` 封送到构造捕获的 UI `SynchronizationContext` |
| `PlaylistViewModel` | `IPlaybackService`, `IFileDialogService`, `ITrackMetadataReader`, `IPlaylistFileService`（Phase 18） | `Track`、`RepeatMode`、`QueueState`、`MoveTracksArgs`、`PlaylistImportReport`、`File.Exists` |
| `PlaylistsViewModel` | `Func<Playlist, PlaylistViewModel>`, `IPlaybackService`, `ILibraryScannerService`, `ILibraryCache`, `IPlaylistFileService`（Phase 18）, `ILibraryRootScanner`（Phase 25） | `Playlist`、`PlaylistViewModel`、`LibraryDiff`、`PlaylistImportReport`；Phase 24 起私有持有隐藏库播放队列（`_libraryPlayback`，不进 `Playlists`）；Phase 25 文件夹刷新按队列成员差分 |
| `MainWindow` | `MainViewModel`, `ISettingsPersistence` | `Window`, `SystemParameters`, `ConfirmDialog`（Phase 31 订阅 `Player.OutputDeviceError` 防重入提示） |
| `SettingsDialog` | `ISettingsPersistence`, `IPlaybackService`（Phase 13）, `PlayerViewModel?`（可选，保存后同步/获取可用输出设备）, `IFileDialogService` | `Window`, `App.GetService<>()`、`AudioOutputMode`/`AudioOutputModes`（Phase 31/32 统一落盘设备与输出模式并在关窗后异步调 `ApplyDialogOutputDeviceAsync`） |
| `EqualizerDialog`（Phase 14） | `ISettingsPersistence`, `IPlaybackService`, `PlayerViewModel?`（可选，保存后同步 EqualizerEnabled） | `Window`, `App.GetService<>()`；直写 `_playbackService.EqualizerConfig` 实时预览 + `EqualizerConfig.Create` / `EqualizerPresets` |
| `TitleBar`（Phase 17） | — | `SystemCommands` / `WindowChrome` / `SystemParameters` / `Window.GetWindow(this)`；作用于宿主 Window 的 chrome 行为 |
| `PlayerBar` | — | `PlayerViewModel`（`DataContext as PlayerViewModel`）、`AudioOutputMode`；跨级访问 `Playlists.CurrentPlaylist.Prev/NextTrackCommand`（2026-10-24 起）与 Phase 4 ▶ DataTrigger 的 `ViewedPlaylist.PlayCurrentCommand`；Phase 31/32 弹出深色 `ContextMenu` 调 `SelectOutputModeAsync` / `SelectOutputDeviceAsync` 与三档窄窗布局自适应；Phase 31.1 订阅宿主 `Window`（`Deactivated` / `LocationChanged` / `StateChanged` / `PreviewKeyDown`，并在 `Unloaded` 退订）控制 `< 685px` 悬浮 `VolumePopup` 与滚轮步进 |
| `PlaylistView` | — | `PlaylistViewModel`（`DataContext as PlaylistViewModel`）；订阅 `PropertyChanged`（含 `HasSourceFolder` 触发工具栏复评）/ `Queue.CollectionChanged`；Phase 5 直接消费 `DragDropExtensions` / `DropInsertionAdorner` / `MoveTracksArgs`，但全部走 RelayCommand 与 VM 通信；Phase 6 双击路由走 `App.GetService<PlaylistsViewModel>().HandleDoubleClickPlay`；Phase 18 消费 `PlaylistImportUi` / `DragDropExtensions.FilterPlaylistPaths` + await VM 公开方法（导入/导出，非命令），导出错误经 `ConfirmDialog.ShowError`；Phase 31.2 基于 `ToolbarActionsPanel.ActualWidth` 驱动宽窄自适应（`< 600 LOC`） |
| `PlaylistsSidebarView` | — | `PlaylistsViewModel`（`DataContext as PlaylistsViewModel`）；订阅 `PropertyChanged` / `Playlists.CollectionChanged`；消费 `PromptDialog`；Phase 18 消费 `PlaylistImportUi` / `DragDropExtensions.FilterPlaylistPaths` + await `ImportPlaylistFileAsync`（导入按钮与列表文件拖拽） |
| `NAudioPlaybackService` | `IPlaybackService`, `IAudioOutputFactory`（Phase 31 经 `[ActivatorUtilitiesConstructor]` 注入 `WasapiAudioOutputFactory`） | `MediaFoundationReader`（Phase 30 起经 internal `MediaFoundationAudioSource` / `IAudioSourceFactory` 包装）, `WasapiPlayer`（经 `IAudioOutputFactory` 创建）, `VolumeSampleProvider`, `SampleAggregator`（Phase 13；Phase 30 起含后台 FFT 线程与 `IDisposable`）, `EqualizerSampleProvider`（Phase 14，在 `PlaybackChain` 构建时按曲创建）, private `PlaybackChain`（Phase 30/31，含可空 `Output`、`OutputFaulted` 与 `_playIntentVersion`） |
| `WasapiAudioDeviceManager`（Phase 31/32） | `IAudioDeviceManager` | `NAudio.CoreAudioApi.MMDeviceEnumerator`（经 internal `IAudioEndpointProbe` 隔离，仅 `EnumerateDevices()` 按需枚举并释放 COM 包装；锁内统一维护设备与 `OutputMode` 偏好） |
| `WasapiAudioOutputFactory` + `WasapiManagedWavePlayer`（Phase 31/32） | `IAudioOutputFactory`, `IAudioDeviceManager` | `WasapiPlayerBuilder` / `MMDeviceEnumerator`（经 internal `IWasapiOutputBackend` 隔离）、internal `ExclusiveWaveFormatNegotiator` 与 `ExclusiveSilenceGateWaveProvider`；`WasapiManagedWavePlayer` 负责随 `Dispose` 释放外部 `MMDevice`、独占静音门控暂停、三档周期回退与中文 HRESULT 异常诊断 |
| `Win32FileDialogService`（Phase 20 起在 **WPF 壳**的 `D-player/Services/`，命名空间仍是 `DPlayer.Services`） | `IFileDialogService` | `Microsoft.Win32.OpenFileDialog` / `OpenFolderDialog` / `SaveFileDialog`（Phase 18 导出） |
| `JsonSettingsPersistence` | `ISettingsPersistence` | `File`, `JsonSerializer`, `Environment.SpecialFolder` |
| `JsonPlaylistService` (Phase 6) | `IPlaylistService` | `File`, `JsonSerializer`, `Environment.SpecialFolder` |
| `LibraryScannerService` (Phase 10) | `ILibraryScannerService` | `Directory.EnumerateFiles`, `AudioConstants.Extensions` |
| `JsonLibraryCache` (Phase 10) | `ILibraryCache` | `File`, `JsonSerializer`, `Environment.SpecialFolder` |
| `PlaylistFileService` (Phase 18) | `IPlaylistFileService` | `File`, `Path`, `Encoding`（CodePages/GBK 经 internal `PlaylistFileEncoding`）, `AudioConstants.AudioExtensions`；内部编排 `M3uParser` / `PlsParser` / `M3u8Writer`（均 internal，不出模块） |
| `AtlMetadataReader` | `ITrackMetadataReader` | `ATL.Track`（封装隔离） |
| `PlayStateToIconConverter` / `RepeatModeToIconConverter` / `BoolToVolumeIconConverter`（Phase 16） | — | `Application.Current.FindResource` 查 `Themes/Icons.xaml` 的 `Icon.*` Geometry（依赖 App.xaml 已合并该字典） |

---

## 3. 历史债务（全部已偿）

Phase 2–5 的 5 项债务均已在当时阶段偿还，保留摘要供追溯：

| 债 | 内容 | 偿还 |
|---|---|---|
| #1 | VM 持有 `BitmapImage`（WPF 类型泄漏） | Phase 6 引入转换器；Phase 7 改为 `byte[]` |
| #2 | `IPlaybackService` 缺自然播完信号 | Phase 2 增加 `TrackEnded`（200ms 容差） |
| #3 | settings.json 双写者无合并纪律 | Phase 3 `UpdateAsync(Func<>)` 锁内读改写 |
| #4 | 元数据读取硬编码 `ATL.Track` | Phase 3 `ITrackMetadataReader` |
| #5 | `RemoveTrack` 未顶替 `_playToken` | Phase 5 `RemoveTrack` / `MoveTracks` 入口自增 |

当前没有待还债务；历史细节见 git 历史与 Phase 15 审计报告。

## 4. 已识别的"过度抽象"（pre-emptive abstraction）—— **已于 Phase 31 清零**

| 接口 | 实现 | 状态 |
|---|---|---|
| `IAudioDeviceManager` | `WasapiAudioDeviceManager`（取代原 `StubAudioDeviceManager`） | **已消费**：DI Singleton 注册并注入 `PlayerViewModel` 与 `WasapiAudioOutputFactory` |
| `IAudioOutputFactory` | `WasapiAudioOutputFactory`（取代原 `StubAudioOutputFactory`） | **已消费**：DI Transient 注册并经 `[ActivatorUtilitiesConstructor]` 注入 `NAudioPlaybackService` |

**当前状态（2026-12-15）：** 耦合审计 `M6 registered-but-unconsumed services = none`，仓库已无未消费的预留接口/Stub；`StubAudioDeviceManager.cs` 与 `StubAudioOutputFactory.cs` 已删除。仍遵循既有准则：**不要再新增未消费的预留抽象**，新需求落地时再抽接口。

---

## 5. 隐式契约（注释里有，类型系统里没有）

这些"潜规则"目前靠注释和惯例维持，是未来重构时最容易踩的坑：

| 契约 | 位置 | 风险 |
|------|------|------|
| `NAudioPlaybackService` 必须在 UI 线程构造 | 注释 + `SynchronizationContext.Current ?? new()` 容错 | 后台线程解析会**静默失效**（事件不到 UI） |
| `Themes/Controls.xaml` 中 Slider 模板的 `PART_Track` 命名 | `PlayerBar.xaml.cs:FindName("PART_Track")` | 重命名会**静默禁用**单击跳转 |
| `DurationChanged` 必须在 `TrackChanged` 之前触发 | VM 隐式依赖此顺序计算 `PositionNormalized` | 颠倒顺序首帧 UI 异常 |
| `_isInitializing` 标志的生命周期 | VM 构造期间防止 `OnVolumeChanged` 写盘 | 若 ctor 之外有人写 `Volume` 会破坏不变量 |
| `Window_Closing` 是 `async void`，WPF 不会等 await 完成 | ✅ Phase 4 改用 cancel-and-close（commit `9bae7ce`）—— 首次 `e.Cancel=true` + `_isClosing` 标志，跑完异步链再 `Close()` | 已不再依赖"靠 DisposePlayback 幂等性救场"的降级方案 |
| `Volume` setter 跨线程写 `VolumeSampleProvider.Volume` | UI 线程写，WASAPI render 线程读，无同步原语 | 实践无问题；如改非原子类型会爆 |
| **Phase 2 新增** | | |
| `Stop()` vs `Unload()` 语义差异 | `IPlaybackService` 两个独立方法 + 各自 XML 注释 | 用 `Stop()` 替代 `Unload()` 会让"清空队列后按 Play"重播刚才那首；用 `Unload()` 替代 `Stop()` 会让 `Pause→恢复` 失效 |
| `PlayTrackAtAsync` 必须自增 `_playToken` 后再 `await` | 注释 + `if (myToken != _playToken) return` 守卫 | 任何新增的 `await` 后忘记校验 token 都会留下重入窗口 |
| `PlaylistView.RefreshCurrentIndicator` 用 `x:Name` 定位 ▶ 标记（Phase 16 起为 `Path`） | `FindChildByName<Path>(container, "PART_Marker")` + 切 `Visibility` | 不再依赖列序；Phase 16 标记由 TextBlock 改 Path（实心三角），改名会失效但不会错位 |
| **Phase 3 新增** | | |
| `PlayerVM` / `PlaylistVM` 互不持引用 | 注释 + spec §2.1 | 任何一方加入对另一方的字段引用都会让 MainViewModel Facade 退化为转发层；spec 明确此为硬规则 |
| DI 注册顺序：PlayerVM **先于** PlaylistVM | `Extensions/ServiceCollectionExtensions.cs` 注释 | PlayerVM 在 ctor 中订阅 5 个 transport 事件；若 PlaylistVM 先构造，它的 TrackEnded 订阅会先收到事件，可能让 PlayerVM 错过开头几次 PositionChanged（实践上 LoadAsync 还没开始，未观察到，但显式顺序更稳） |
| `UpdateAsync` mutator 内不可读 WPF DP | `MainWindow.xaml.cs:Window_Closing` 注释 | `.ConfigureAwait(false)` 把闭包扔到 threadpool；DP 读取必须先在 UI 线程捕获到局部变量再 await。违反时 `Left/Top/Width/ActualHeight` 抛 `InvalidOperationException`，被外层 catch 静默吞掉 → 窗口几何不保存 |
| `IPlaybackService.TrackChanged` 携带 `Track?`（可为 null） | 接口 XML 注释 + `NAudioPlaybackService.Unload()` 实现 | `Unload()` 广播 `TrackChanged(null)` 通知 VM 清屏；VM 端 handler 必须 null-safe（已用 `?.AlbumArt`） |
| `PlaylistViewModel.PlayTrackAtAsync` 期间 `RemoveTrack` 非当前曲未自增 `_playToken` | ✅ Phase 5 已偿（commit `170bca8`）—— `RemoveTrack` 与新增的 `MoveTracks` 入口都加 `_playToken++` | 历史遗留，已不再是隐式契约（debt #5 关闭） |
| **Phase 4 新增** | | |
| `MainWindow.Window_Closing` 必须用 cancel-and-close 模式 | `MainWindow.xaml.cs:Window_Closing` 注释 + `_isClosing` 标志 | `async void` 多 await 时第一个 await yield 后 WPF 立即继续关闭流程，`ShutdownMode.OnLastWindowClose` 触发 `Application.Shutdown → Dispatcher.InvokeShutdown`，后续 await 续延 post 到死 dispatcher 上**永不运行**。Phase 4 加 queue.json 写盘后从 2 个 await 涨到 4 个，settings 还能写但 queue 永远不更新（commit `9bae7ce` 用此模式修复）。任何新增 await 都要遵守此纪律 |
| WPF inline `Style` 必须 `BasedOn="{StaticResource {x:Type X}}"` | `PlayerBar.xaml` ▶ 按钮 inline Style 注释 | `<X.Style><Style TargetType="X">` 没有 `BasedOn` 会完全替换 `Themes/Controls.xaml` 中的隐式 Style，回退到 OS 原生外观（Button 白底灰框、Slider 灰色等）。Phase 4 ▶ 按钮加 DataTrigger 时漏 BasedOn → 按钮变白底（commit `ca66fa9` 修复）。Code review checklist：看到 inline Style 就检查 BasedOn |
| **Phase 5 新增** | | |
| 拖拽 View/VM 边界：DragEventArgs / DataObject / AdornerLayer 不得渗入 VM | `PlaylistViewModel.DropExternalFiles(IReadOnlyList<string>)` / `MoveTracks(MoveTracksArgs)` 接口签名 + 注释 | 让 VM 仍可单测、保持 PlayerVM/PlaylistVM 不持引用的拓扑。任何把 OLE 类型/事件参数下推到 VM 的修改都倒退此契约 |
| `MoveTracks` 必须用对象身份（`ReferenceEquals` / `ReferenceEqualityComparer.Instance`）回找 CurrentIndex 与 _shuffleHistory | `PlaylistViewModel.MoveTracks` 注释 | Track 是 `sealed record`，结构相等会让 `Queue.IndexOf(currentTrackObj)` 在出现重复占位时返回首个等价匹配而非原始那一个 → ▶ 跟到错的曲、Shuffle 历史塌陷。code-behind 多选拖拽收集源索引也同此规则（`QueueList_PreviewMouseMove` 用 `ReferenceEqualityComparer` HashSet 扫一遍 Queue） |
| WPF DP 优先级 `local > trigger setter > style setter`：要被 trigger 改的属性默认值必须放进 Style.Setter | `PlaylistView.xaml` `QueueListBorder` 注释 + `wpf-local-value-defeats-style-trigger` memory | 写成元素的 local attribute 会让 trigger 永远赢不了，触发器静默失效（Phase 5 拖拽边框高亮初次落地踩了，commit `214d595` 修） |
| WPF DragDrop 是冒泡 RoutedEvent；子元素 `Handled=true` 后父 handler 不再触发 → 清理逻辑必须在两条路径都做 | `PlaylistView.xaml.cs` `QueueList_Drop` finally + `Root_Drop` 注释 | 假定事件会冒泡上来清 Adorner / IsDragOver 会让高亮卡死（commit `a80afdd` 修） |
| WPF ListBox `PreviewMouseLeftButtonDown` 不消费事件时仍会触发自身的塌选；多选拖拽必须主动拦 | `PlaylistView.xaml.cs:QueueList_PreviewMouseLeftButtonDown` `_pendingSingleSelectItem` 状态机注释 | "Ctrl+多选 → 在已选项上点 → 默认行为塌为单选" 在 PreviewMouseMove 启动 DoDragDrop 之前就发生，多选拖拽静默退化为单项拖；commit `af51dde` 用"按下时拦 + MouseUp 补单选"的状态机修复 |
| `Root_DragEnter` 高亮前必须 `FilterAudioPaths` 检查 | `PlaylistView.xaml.cs:Root_DragEnter` 注释 | 仅看 `FileDrop` 存在就亮，会让文件夹/全非音频也亮（光标已显示禁止但边框还紫，视觉冲突）；commit `7af6bec` 修 |
| **Phase 6 新增** | | |
| `IPlaylistService.LoadAsync` 隐式契约：绝不抛 | `JsonPlaylistService.LoadAsync` catch-all + 注释 | 任何异常逃出会让 `PlaylistsViewModel.Hydrate` 抛 → 应用启动崩溃。文件不存在/JSON 损坏/版本不匹配/反序列化得 null 全部走静默 fallback；v1→v2 迁移失败也吞掉，下次重迁（幂等） |
| `PlaylistsViewModel.StateChanged` 不因 `IsActivePlaylist` 设值触发 | `PlaylistsViewModel.OnPlaylistVmPropertyChanged` 注释 | `RecomputeIsActiveFlags` 批量设 `IsActivePlaylist` 会触发 `PropertyChanged`；若 `StateChanged` 不过滤会 echo 回 save → 无意义写盘 |
| `PlaylistView.RefreshCurrentIndicator` 必须检查 `IsActivePlaylist` | `PlaylistView.xaml.cs:RefreshCurrentIndicator` 注释 | 用户切到非播放歌单查看时，`CurrentIndex` 仍是该歌单的本地光标；不 guard 会让 ▶ 在非播放歌单上点亮（视觉与音频脱钩） |
| `PlaylistView.QueueList_MouseDoubleClick` 走 `PlaylistsViewModel.HandleDoubleClickPlay` | `PlaylistView.xaml.cs:QueueList_MouseDoubleClick` 注释 | 直接调 `_vm.PlayTrackAtCommand` 不会切 `CurrentPlaylistId` → 跨歌单双击时 sidebar ▶ 标记不移动、`IsActivePlaylist` 不更新 |
| `PlaylistsSidebarView.RefreshActiveMarker` 用 `x:Name` 定位活跃标记（Phase 16 起为 `Path`） | `FindChildByName<Path>(container, "PART_SidebarMarker")` + 切 `Visibility` | Phase 16 移除 `FindChildByOrder<TextBlock>(container,0)`（序数定位），改 x:Name 定位，消除 DataTemplate 加列静默错位隐患 |
| 删除当前播放歌单会停止播放 | `PlaylistsViewModel.RemovePlaylist` | Phase 12 改为：调 `_player.Stop()` + `_player.Unload()` + 清空 `CurrentPlaylistId`，▶ 标记消失。`PlaylistsViewModel` 新增 `IPlaybackService` 依赖 |
| **Phase 10 新增** | | |
| `ILibraryCache.LoadAsync` 隐式契约：绝不抛 | `JsonLibraryCache.LoadAsync` catch-all + 注释 | 与 `IPlaylistService.LoadAsync` 同隐式契约。任何异常逃出会让 `RescanSinglePlaylistAsync` 抛 → 应用启动崩溃或手动刷新失败。文件不存在/JSON 损坏/反序列化得 null 全部走静默 fallback 到空字典 |
| `LibraryScannerService` 不依赖 Views 层 | `Models.AudioConstants` 提取 + `Services/LibraryScannerService.cs` | Phase 10 前音频后缀白名单在 `DragDropExtensions`（View 层）；`LibraryScannerService` 需要用同一白名单但不能反向依赖 Views。已提取到 `Models.AudioConstants` 消除层级违规。Code review：新增扫描相关逻辑时确保不引用 `Views.Controls` 命名空间 |
| **Phase 11 新增** | | |
| SettingsDialog.Show 在 Loaded 中 async 读盘 | `SettingsDialog.xaml.cs:OnLoaded` | 与 MainWindow_Loaded 同模式（async void + try/catch）；文件极小（几百字节） |
| **Phase 12 新增** | | |
| Shuffle/Repeat 是全局设置（PlaylistsViewModel 持有） | `PlaylistsViewModel.ShuffleEnabled/RepeatMode` + `PlaylistViewModel.Container` | `PlaylistViewModel` 通过 `Container` 属性读取全局状态；`Container` 由 `HookPlaylistVm` 设置，null 时 fallback 到 false/Off |
| `PlaylistView.RefreshCurrentIndicator` 改用 `FindChildByName` | `PART_Marker` / `PART_Title` x:Name（Phase 16 起 `PART_Marker` 为 `Path`） | 不再依赖视觉树列序；DataTemplate 加列不再导致 ▶ 错位 |
| 表头排序物理重排 Queue | `PlaylistViewModel.SortBy` | `Queue.Clear()` + `Queue.Add()` 重排后 `CurrentIndex` 跟踪当前播放曲新位置 |
| `ApplyCachedMetadataSync` 旧缓存回读 TrackNumber | `PlaylistsViewModel.ApplyCachedMetadataSync` | 缓存条目 `TrackNumber` 为 null 时调 `ReadAsync` 补全，保证 # 列持久化 |
| GridSplitter DragDelta 实时限制列宽 | `MainWindow.xaml.cs` | 侧边栏/曲目信息列宽不超过窗口宽度一半；`HorizontalChange` 方向判断左右不同 |
| **Phase 13 新增** | | |
| 频谱事件必须经 UI 线程封送 | `NAudioPlaybackService.OnSpectrumDataReady` + `_syncContext.Post` | `SampleAggregator.SpectrumDataReady` 在**后台分析线程**（Phase 30 起为 `DPlayer.SpectrumFft`，Phase 13–29 为 NAudio 渲染线程）触发；不封送直接广播会让 `PlayerViewModel.HandleSpectrumData` 跨线程触碰绑定属性，抛 `InvalidOperationException` |
| `PlayerViewModel.HandleSpectrumData` 不得重复 32-bar 映射 | `PlayerViewModel.HandleSpectrumData` 注释 | `SampleAggregator` 已完成 FFT→对数分桶→32 bars；VM 只做灵敏度增益 + 指数平滑。二次映射会双重压缩频谱（曾有 double-log binning bug，commit `51a04c6` 修） |
| `SpectrumConfig` 是 record（引用类型），mock 需预设实例 | `PlayerViewModelSpectrumTests` 构造函数注释 | NSubstitute 对 record 属性默认返回 null；`OnSpectrumEnabledChanged` 读 `_player.SpectrumConfig with {...}` 会 NRE。测试须 `_player.SpectrumConfig.Returns(new SpectrumConfig())` |
| `SettingsDialog.Save_Click` 不得 `ConfigureAwait(false)` | `SettingsDialog.xaml.cs:Save_Click` | await 后需直接写 `PlayerViewModel` 属性同步频谱设置；`ConfigureAwait(false)` 会把续延扔到 threadpool，跨线程写 VM 观察属性触发绑定更新会异常（commit `a76d92a` 修） |
| 设置保存后批量同步 VM 不得逐字段再持久化 | `PlayerViewModel.ApplyDialogSettings` + `SettingsDialog.Save_Click` | 对话框已 `UpdateAsync` 一次；批量同步在抑制标志下设置 Volume/Spectrum*，只同步播放服务与 UI，不再为每个字段触发一次 settings.json 读改写。回归：`PlayerViewModelTests.ApplyDialogSettings_UpdatesFields_WithoutPerFieldPersistence` |
| `SpectrumView` 用 `CompositionTarget.Rendering` 必须在 `Unloaded` 解绑 | `SpectrumView.xaml.cs` 构造函数 | 全局渲染事件持有控件引用；不解绑会导致控件无法回收（内存泄漏） |
| **Phase 14 新增** | | |
| `EqualizerSampleProvider` 的配置下发必须走 `Volatile.Write` + 音频线程 `Interlocked.Exchange`（Phase 30 起），**不得**在音频 `Read` 里加锁；配置只在缓冲边界生效 | `Services/EqualizerSampleProvider.cs` | 旧实现用 buffer 粒度 `lock` 互斥；Phase 30 改成发布不可变 `EqualizerConfig` 引用，UI 不再阻塞音频线程。**`SetPeakingEq` 在 NAudio 3.3.0 会清零 `x1/x2/y1/y2`**（独立探针 0.5 → 0）——Phase 14 起"就地重算保留延迟线状态/拖动不爆音"的表述是误记；保留的语义只有"不重建 `BiQuadFilter` 对象 + 缓冲边界换系数"，跨缓冲状态不保持，复位型爆音属既有行为（状态保持是后续候选，见 [PHASE30-ACCEPTANCE.md](./PHASE30-ACCEPTANCE.md) §7） |
| 立体声必须每声道独立 `BiQuadFilter?[channel][band]` | `EqualizerSampleProvider._filters[channel][band]` | 左右共享滤波器实例会串扰滤波状态 |
| EQ 插入点必须在 `SampleAggregator` 之前 | `NAudioPlaybackService.LoadAsync` | 移到其后会让频谱与 EQ 后听感脱钩 |
| `IPlaybackService.EqualizerConfig` setter 语义对齐 `SpectrumConfig`：存字段 + `_current?.Equalizer.Update` | `NAudioPlaybackService.EqualizerConfig` | 链未建时只存字段；装载安装新链时在 `_chainGate` 内按当前字段重放音量/频谱开关/EQ，所以装载窗口内的改动不会被建链快照覆盖（保证由"安装时重放"提供，不是 setter 单独完成） |
| Phase 29 已删除 `PlaylistsViewModel` 的测试专用 Null Object/internal 2 参构造器 | `PlaylistsViewModel`（只有公开 8 参构造器；测试用 NSubstitute） | 不要再为测试恢复 Null* 类或 internal 构造器；给 `IPlaybackService` 加成员只影响生产实现与测试替身 |
| `EqualizerDialog.Save_Click` 不得 `ConfigureAwait(false)` | `Views/Dialogs/EqualizerDialog.xaml.cs:Save_Click` | 保存后需在 UI 线程写 `PlayerViewModel.EqualizerEnabled`（同 SettingsDialog Phase 13 契约） |
| WPF ComboBox 向空集合添加首项会自动选中 index 0 并触发一次 `SelectionChanged`；`EqualizerDialog.OnLoaded` 填充预设下拉必须在 `_suppress` 窗口内进行 | `EqualizerDialog.xaml.cs:OnLoaded` | 否则打开对话框即误 push 一次 Flat/禁用配置，扰动正在播放的 EQ（Phase 14 code review 拦下的 Critical） |
| `EqualizerDialog` 的取消回滚基准 `_initialConfig` 取“打开瞬间的实时 `_playbackService.EqualizerConfig`”，非二次读盘 | `EqualizerDialog.xaml.cs:OnLoaded` / `OnClosed` | 读盘失败会把回滚基准误置为禁用平直 |
| `EqualizerConfig` 是 record，mock 需预设实例 | `PlayerViewModelEqualizerTests` 构造函数 | NSubstitute 对 record 属性默认返回 null；`OnEqualizerEnabledChanged` 读 `_player.EqualizerConfig with {...}` 会 NRE。测试须 `_player.EqualizerConfig.Returns(new EqualizerConfig())`（同 `SpectrumConfig` 契约） |
| PlayerBar EQ 竖直滑块模板必须自定义（`EqualizerDialog` 的 `EqBandSlider`） | `EqualizerDialog.xaml` `EqBandSlider` | Controls.xaml 早先隐式 Slider 模板横向专用（Phase 31.1 已追加 `Orientation=Vertical` 竖轨触发器供窄窗悬浮音量条使用），EQ 频段仍保留专属 `Width=24` `EqBandSlider` |

| **Phase 16 新增** | | |
| 应用图标均为 `Themes/Icons.xaml` 矢量 `Geometry`（`Icon.*`），活跃态经 `BoolToAccentBrush` 着 `Path.Stroke` | `Themes/Icons.xaml` + 各 View 的 `Path Style=IconPath` | 不再依赖系统 emoji 字体；改图标须同步 Icons.xaml 键与使用处 |
| ▶ 当前/活跃标记为 `Path`（`PART_Marker` / `PART_SidebarMarker`），code-behind 切 `Visibility` | `PlaylistView.xaml.cs` / `PlaylistsSidebarView.xaml.cs` | 标记元素类型由 TextBlock 改 Path；`FindChildByName` 泛型须为 `Path` |
| VM 层无 emoji/图标类型（`VolumeIcon` 已移除） | `PlayerViewModel` | 音量图标改由 View 层 `BoolToVolumeIconConverter` 提供；勿在 VM 重新引入 emoji/Geometry |

| **Phase 17 新增** | | |
| 自绘标题栏按钮必须 `shell:WindowChrome.IsHitTestVisibleInChrome=True` | `Views/Controls/TitleBar.xaml` | 否则 caption 高度（32px）内的点击被拖动吞掉；新增/修改标题栏按钮必查 |
| 最大化内容边距用「WorkArea 偏移 + WindowResizeBorderThickness」常量式计算，不读窗口实际边界 | `TitleBar.xaml.cs:ApplyWindowState` | 读实际边界会因布局时序让 right/bottom 偏大留空（commit `d86694b`）；边距加在 `Window.Content` 根元素上，还原时清零 |
| ComboBox 深色模板由 ToggleButton 承载点击（`ClickMode=Press`），`ContentPresenter` 设 `IsHitTestVisible=False` | `Themes/Controls.xaml:ComboBoxTemplate` | 点击必须落在 toggle 表面才能开合下拉（commit `dd435bd`） |
| 无边框窗（WindowStyle=None + WindowChrome）必须保留 `CaptionHeight=32` | `MainWindow.xaml` + `SettingsDialog`/`EqualizerDialog`/`PromptDialog` XAML | OS 经 caption 负责拖动/双击最大化/Aero Snap；不要手写 DragMove 或移除 WindowChrome |

| **Bug 修复新增（seek / clear，2026-10-05）** | | |
| 单击进度条跳转必须用 `AddHandler(PreviewMouseLeftButtonDownEvent, ..., handledEventsToo: true)` 代码挂接，不能用 XAML 属性 | `PlayerBar.xaml.cs` 构造函数 | 隐式 Slider 样式开启 `IsMoveToPointEnabled`（Phase 13 `781d35d`）后，Slider 类处理器按轨道时先置 `e.Handled=true`；XAML 附加的实例处理器（不接收已处理事件）被静默跳过 → 单击跳转整体失效。SeekBar 的 Value 是 OneWay，类处理器的本地改值不再回传 VM（音量滑块 TwoWay 故不受影响） |
| `PlaylistViewModel.UnloadCurrentTrack` 必须先检查 `IsActivePlaylist` 再操作 `_player` | `PlaylistViewModel.UnloadCurrentTrack` | `IPlaybackService` 是全局单例：清空/删除非播放中歌单的曲目不得停掉正在播放的歌。`_playToken++` 与 `CurrentIndex=-1` 仍无条件执行 |

| **Phase 18 新增** | | |
| 拖拽双轨白名单：`FilterAudioPaths` 与 `FilterPlaylistPaths` 互不重叠，Drop 处理器必须两个都查 | `Views/Controls/DragDropExtensions` + `PlaylistView` / `PlaylistsSidebarView` 的 DragOver/Drop 处理器 | 只查音频白名单会让 `.m3u/.m3u8/.pls` 被静默丢弃（回到 Phase 18 之前的行为——用户看不到任何反馈）；混合拖入（音频 + 列表文件）时两条管道都要跑 |
| CodePages provider 注册点在 `PlaylistFileEncoding` 的**静态构造函数**里 | `Services/PlaylistFiles/PlaylistFileEncoding.cs`（`Encoding.GetEncoding(936)` 只出现在该类内部） | 静态构造函数保证注册永远早于本类任何解码调用——这是类型不变量，不依赖 App 启动顺序（`RegisterProvider` 幂等，csproj 无需加包：net11.0 仍框架隐含，显式引用触发 NU1510；Phase 28 实测 net11.0 ref pack 含 `System.Text.Encoding.CodePages.dll`、门禁 1 零警告无 NU1510、两条 GBK 单测各 1/1、GUI 端到端导入中文路径无乱码）。**不要**把 GBK 解码搬到别的类型里——搬走就等于把注册时机重新变成一条口头约定 |
| Import 不抛 / Export 抛 | `IPlaylistFileService` 接口 XML 注释 + `PlaylistFileService` 实现 | `ImportAsync` 吞掉 IO/权限/路径异常返回空结果（由 View 的"没有可导入的条目"报告兜住）；`ExportAsync` 必须让异常冒到 VM 转错误文案。把读侧改成会抛 = 崩溃面扩大；把写侧包成不抛 = 用户丢失导出失败反馈 |
| `#EXTINF` / PLS `Title=` / `Length=` 刻意忽略 | `M3uParser` / `PlsParser` XML 注释 | 标题与时长只信音频文件（ATL 读取结果）；要用列表文件的元数据得先定"两个真相来源谁优先"的规则，本阶段刻意不做 |
| 导入报告文案由**格式化器**组装（`PlaylistImportReportFormatter`，Phase 18 在 `Views/Controls`，Phase 20 搬进 `D-player.Core/ViewModels` 以便两壳复用），导出错误文案是 VM 直传的单一分支例外（设计稿 §7.5） | `D-player.Core/ViewModels/PlaylistImportReportFormatter` + `PlaylistViewModel.ExportPlaylistFileAsync` 的 `$"导出失败：{ex.Message}"` | 四个入口（侧边栏按钮/侧边栏拖拽/工具栏按钮/列表区拖拽）共用同一份文案规则，VM 只返回结构化 `PlaylistImportReport`；导出错误是单分支直传、恰好一个调用方，抽 formatter 属于过度仪式。在 VM 里给导入拼中文句子 = 破坏该纪律 |
| `SourceFolder = null` 是导入歌单的身份标记 | `PlaylistsViewModel.ImportPlaylistFileAsync` 的 `Playlist` seed | 设成非 null 会被当作文件夹绑定歌单，触发 library cache 读写与"刷新文件夹"按钮；导入歌单重启后必须走 `LoadMetadataForNormalPlaylistSync` 普通加载路径 |
| `DropExternalFilesCommand` 的"paths 已过滤"契约新增调用方 | `PlaylistViewModel.ImportPlaylistFileAsync`（原本只有 View 拖拽入口） | VM 信任入参已过滤、不二次过滤；导入路径天然满足（过滤在服务层 `Classify` 完成）。任何新增调用方必须自己保证路径已过滤 |

| **Bug 修复新增（播放链并发 / 曲尾停止，2026-10-06）** | | |
| 播放链生命周期（`LoadAsync` 重建 / `Unload` / `Dispose` / 传输命令）统一受 `_chainGate` 串行化；持锁期间不得 await。**Phase 30 起装载重活（打开 reader、`Init` 输出、旧链 stop/dispose）在 `_chainGate` 之外、由 `_loadGate` 串行化** | `NAudioPlaybackService` 全部取锁点（`LoadAsync` 的两段临界区、`Play`/`Pause`/`Stop`/`Seek`/`Unload`/`Dispose`） | 缺串行化时，重叠的 `LoadAsync`（或并发 `Unload`）会释放前一次正在使用或构建的链 —— 早期三个共享字段被交错读写，异常从链内部抛出并冒进 `async void` 事件处理器（进程崩溃）。**NAudio 3 的 guarded dispose 不使这条失效**（它只保护 NAudio 自己的对象）。装载取消靠 `_loadCancelVersion` 代际：Unload/Dispose 递增，装载回到闸门时若代际已变（或 `_disposed`）就释放新链不安装；安装新链时在同一临界区内按当前字段重放音量/频谱开关/EQ；安装后的 Position/Duration/Track 三条事件合成**一次封送**，在 UI 线程复核当前链身份后才派发。**已知边界**：排队等 `_loadGate` 的装载不会被等待期间发出的 Unload 取消（它在轮到时才取代际快照），Unload 只对已进入装载的调用生效。commit `cb5ca1a`，Phase 19 迁移到 `WasapiPlayer`，Phase 30 重构为 `PlaybackChain` |
| `OnPlaybackStopped`（播放线程回调）**不得**取 `_chainGate` | `NAudioPlaybackService.OnPlaybackStopped` | 持锁方可能正阻塞在输出类的 `Stop()` / `Dispose()` 上等待播放线程退出（`NAudio.Wasapi 3.3.0` 随包 XML 文档只把 `Dispose` 标为 "Stops playback (blocking) and releases all resources"，`Stop` 仅 "Stop playback and flush buffers" —— 阻塞面按两者计，别只盯着 `Stop()`）；在回调里取同一把锁会立即死锁。该方法先用 `ReferenceEquals(Volatile.Read(ref _current), chain)` 判当前链、再读 `chain.Source.TotalTime/CurrentTime`（防御式，并发拆除中的 source 会抛）。**失效模式：本仓未配置任何逐条测试超时，这条纪律被改坏时表现为跑测试挂起（stall）而非失败**；确定性覆盖是 `NAudioPlaybackServiceDeterministicTests.Stop_RaisesPlaybackStoppedSynchronously_DoesNotDeadlock` |
| `TrackEnded` 只代表"曲目自然播完"：任何主动停止（`Stop()` / `Unload()` / `Dispose()` / 切歌摘下旧链）都必须**先**置该链的 `StopRequested = true`，`Play()` 开新播放会话时清零 | `PlaybackChain.StopRequested`（`OnPlaybackStopped` 命中即提前返回） | 用户停止与自然播完都只表现为一次 `PlaybackStopped`，输出类不告知发起方；仅凭"播放头距 TotalTime ≤ 200ms"无法区分，漏置位 = 曲尾 200ms 内按停止被误判为播完并自动推进下一首。该不确定性不随实现（同步/异步派发、`WasapiOut`/`WasapiPlayer`）变化。**真机回归只有一条落在本标记上**：`NAudioPlaybackServiceStopSemanticsTests.Stop_WhenPlayheadIsAtTrackEnd_DoesNotRaiseTrackEnded`；门闩编排的确定性覆盖是 `NAudioPlaybackServiceDeterministicTests.Stop_WhenPlayheadAtEnd_DoesNotRaiseTrackEnded` / `NaturalEnd_RaisesTrackEndedOnce` / `ReplacedChain_LatePlaybackStopped_IsIgnored` |
| **Phase 19 新增（依赖迁移后的测试栈契约）** | | |
| 测试栈 = xunit.v3（`OutputType=Exe`）+ 单一 runner（MTP）；5 条真实音频以 `Category=AudioDevice` + `[Collection("AudioDevice")]` 从默认门禁拆出，`-Audio` 单独跑 | `Tests/D-player.Tests.csproj` + 仓库根 `global.json` + `Tests/Services/NAudioPlaybackService*Tests.cs` | 2026-11-02 起 csproj 只保留 `xunit.v3` + `NSubstitute`（已移除 `Microsoft.NET.Test.Sdk`、`xunit.runner.visualstudio`、`coverlet.collector` 与 `TestingPlatformDotnetTestSupport`）。`dotnet test` 依赖 `global.json` 的 MTP runner opt-in，删掉即失败；两条测试命令都不能加 `--nologo`（零测试运行 + 退出码 8）。默认门禁 409，音频 5（总数 414）；计数口径见 §5 的「测试计数口径」行。 |
| 输出工厂 `WasapiAudioOutputFactory`（Phase 31 取代 `StubAudioOutputFactory`）返回 `WasapiPlayer`（共享 + 事件同步 + 100ms）；仓库 `#pragma warning disable` / `NoWarn` 数为 **0** | `Services/WasapiAudioOutputFactory.cs`、`Services/IAudioOutputFactory.cs` | Phase 19 收尾将原占位工厂从 legacy `WasapiOut` 迁到 `WasapiPlayer` 并清零过时 API 抑制；Phase 31 由 `WasapiAudioOutputFactory` 接管生产工厂并由 `NAudioPlaybackService` 经 DI 消费 |
| **断点续播（2026-10-06）** | | |
| 断点续播的写入时机（暂停/停止/切歌**立即**写、播放中由 `PositionChanged` 驱动但**最多 30 秒一次**、关闭时 `CleanupAsync` 兜底写）与恢复语义（**只就位不出声**；文件缺失/不在歌单则跳过并提示一次；恢复时把 `CurrentPlaylistId` 同步到曲目所属歌单） | `PlayerViewModel.SaveLastPlayedState` / `TrySaveLastPlayedState` / `CleanupAsync`、`MainViewModel.RestoreLastPlayedAsync`、`PlaylistsViewModel.FindPlaylistTrackByPath`、`Views/MainWindow.xaml.cs`（提示） | 每次 `PositionChanged` 无条件写盘 ≈ 30Hz 读改写，会持续打盘并与 `ISettingsPersistence` 的锁内读改写互相排队；恢复路径**不得**调用 `Play()`（启动主动出声违背"本地优先、不打扰"，`▶` 才出声）；无当前曲目时不得写（清空队列/卸载后旧断点仍有效）；恢复成功后必须立即回写一次，否则"启动后马上退出"会把位置退回 0。归属同步是 2026-10-24 补的：旧版本从 `ViewedPlaylist` 发起播放不同步指针，升级后首次启动可能"恢复曲目属于 B、CurrentPlaylistId 仍是 A"，不修正会让 ▶ 出声后的 `TrackEnded` 守卫推进 A（`Tests/ViewModels/PlaybackResumeTests.cs` 现有 24 条覆盖以上各点） |

| **Phase 20 新增（两壳并存后的跨壳契约）** | | |
| Core 必须 WPF-free | `D-player.Core/**/*.cs` 不得出现 `System.Windows.*` / `PresentationFramework` / `ICollectionView` / `CollectionViewSource`（grep 自检见 PROJECT.md §9） | 一旦 Core 引到 WPF 类型，第二壳就被拖回 WPF，Phase 20 的全部收益（一份逻辑两套 UI）作废，且这类污染很容易在"顺手用个 `ICollectionView` 视图"时重新长回来（`SortedView` 就是这么被删掉的） |
| 两壳共用**同一份** VM/Service，不许复制实现 | `D-player.Core` 是唯一的功能真相源；壳里只放 UI 与该壳专属服务 | 任何"壳侧自己实现一遍"的改动（排序、推进算法、持久化、双击语义）都会在两壳之间造出静默行为漂移，而本项目现在只有 WPF 侧有真机回归习惯 |
| 同一手势必须走 Core 里**同一个**公开入口 | 双击：`Views/Controls/PlaylistView.xaml.cs` 与 `D-player.WinUI/MainWindow.xaml.cs` 都调 `PlaylistsViewModel.HandleDoubleClickPlay(target, index)` | 实施中曾在 Core 新增 `PlaylistViewModel.PlayIndexAsync(int)` 让 WinUI 直进 `PlayTrackAtAsync`，绕开 `PlayTrackAt` 开头的 `_shuffleHistory.Clear()` → 随机模式下两壳双击语义分叉（WinUI 持续蚕食未播池，`RepeatMode.Off` 时可返回 −1 而 WPF 继续播）。该 API 已删除。**并行 API 本身就是漂移源**；由 `PlaylistsViewModelTests` 的越界事实 + "共享入口派出了播放调用"的事实（断言的是 `_player.Received(1).LoadAsync(...)` / `Play()` 这类**派发**，不是真的听见声音——是否出声仍属需用户真机确认，见对比材料）+ "两壳同一入口"这条纪律共同守护 |
| 用户数据目录由壳注入 | `AddDPlayerCore(IConfiguration, DPlayerDataPaths)` + 各壳的 `FolderName`（WPF `D-player` / WinUI `D-player-winui`） | 三个持久化服务的 `SemaphoreSlim` 只在单进程内生效，跨进程无协调：共用目录 → 两壳互相覆盖对方的 queue/settings。`LegacyDataMigration` 只由 WPF 壳调用：跑两遍会把同一份旧数据搬进两个目录，此后两边互相看不见（回归由 `Tests/Configuration/DPlayerDataPathsTests.cs` 的壳路径钉桩托住，**但那只钉 Core 侧的组合逻辑，钉不住壳传错名字**） |
| 每壳自己注册 `IFileDialogService` | WPF `App.xaml.cs` → `Win32FileDialogService`（Phase 22 起三方法异步，内部仍是同步对话框 + `Task.FromResult`）；WinUI `D-player.WinUI/App.xaml.cs` → `WinUiFileDialogService`（Phase 22 起真实 picker，取消/失败返回空集合或 null） | Core 的 `PlaylistViewModel` 工厂在**被调用时**才 `GetRequiredService<IFileDialogService>()`：漏注册时 `GetRequiredService<MainViewModel>()` 仍成功，**第一次构造歌单才炸**。`Tests/Extensions/AddDPlayerCoreTests.cs` 钉住 Core 图（含"真的构造一个歌单 VM"这一步），但按构造它钉不到壳侧那条注册 —— 缺这条防护的原因是 WinUI 不在 `.slnf` 里（见下） |
| 门禁 1/2 走 `D-player.slnf`（每次改动，`-Fast`）；WinUI 单工程构建是门禁 3（`-Full`，每个 Phase 22 任务必跑） | 门禁 1 `dotnet build D-player.slnf -c Debug --nologo -v q`；门禁 2 `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"`（310，2026-11-11 Phase 27 实现实跑；Phase 26 验收 294 / Phase 25 收尾 283 为历史读数）；`-Audio` 追加 5 条真实音频集成；门禁 3 `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q`（0 警告 0 错误）。`powershell -File tools/verify-gates.ps1 -Fast` 跑 1/2，`-Full` 跑 1/2/3 | 隔离的是 Windows App SDK 的成本（一次 restore 9 个子包、首次约 8.1 分钟、self-contained 输出目录巨大），所以 WinUI 仍不进 `.slnf`。**代价必须一起记**：门禁 3 只覆盖编译，WinUI 的 XAML 运行时模板挂接、`NavigationView` 左栏逻辑、`AppWindow.Closing` 落盘没有自动回归，只能靠真机手测与验收清单。任何 Core 公开面变化（构造参数 / `IFileDialogService` 成员 / `HandleDoubleClickPlay` 元数 / `ViewedPlaylist` setter 等）或 WinUI 改动都必须跑 `-Full`，否则门禁 1/2 全绿而壳已编译不过。增量单壳构建实测 9.31 秒（工作实例：A5 的"死 using"整理） |
| 仓库根级新工程必须进 `D-player.csproj` 的 glob 排除集 | `Tests/**`、`D-player.Core/**`、`D-player.WinUI/**`、`tools/**` 四组 `Compile/Page/ApplicationDefinition/Resource/None/EmbeddedResource Remove` | WPF SDK 生成的 `*_wpftmp.csproj` 会从仓库根重新 glob；漏掉就是重复编译（AssemblyInfo 重复 / xunit 引用缺失）或 `MC3074`/`CS0234`（WPF 侧没有 `Microsoft.UI.Xaml`）。这一条在计划里原本不存在，是 Task 1 评审拦下来的（计划勘误见实现计划 Task 1 Step 3 的原地标注） |
| WinUI 的 Mica 只在**根背景透明**时可见 | `D-player.WinUI/MainWindow.xaml` 根 `Grid Background="Transparent"` + `MainWindow.xaml.cs` 的 `SystemBackdrop = new MicaBackdrop()`；三行像素对照写在该文件顶部注释 | 往根 Grid 或任何铺满容器加不透明背景刷 = 材质"看起来消失"（肉眼与截图都像没挂上）。反向陷阱：`DWMWA_SYSTEMBACKDROP_TYPE` 对组合器挂载的 backdrop **不是判据**（本项目实测恒为 0），拿它做断言曾经把已生效的 Mica 误判成"未挂载" |
| 每壳各自负责关闭落盘，且**不得**同步 Dispose 容器 | WPF `Views/MainWindow.xaml.cs:Window_Closing`（cancel-and-close，Phase 4）；WinUI `D-player.WinUI/MainWindow.xaml.cs:AppWindow_Closing` → `await MainViewModel.CleanupAsync()` → `Close()` | 少了这一步，最终断点位置只能靠 30 秒节流或"先暂停"才落盘，WASAPI 设备也不释放。同步 `Dispose(ServiceProvider)` 会抛（`MainViewModel` 只实现 `IAsyncDisposable`）—— WPF 壳 `App.OnExit` 那条是**已知既有缺陷**（数据已落盘，表现为退出码非 0），Phase 20 刻意没有把它复制进第二壳；两处该一起修，属 Phase 20 之后的独立决策 |

| **Phase 21 新增（WinUI 视觉层契约）** | | |
| 令牌三档时长 + 颜色只走主题资源 + 六态齐备 | `D-player.WinUI/Theme/Tokens.xaml`（间距 4/8/12/16/24、圆角 4/8/12、字号 12/13.5/15/20、结构尺寸）+ `Theme/Motion.cs`（`MotionTokens.Fast`=100ms / `Normal`=150ms / `Slow`=200ms + `StandardEasing`）+ `Theme/Styles.xaml`（六态容器模板：default/hover/pressed/selected/focus/disabled）；所有颜色引用 `{ThemeResource …}`，壳内无写死 `#RRGGBB` | 新增第四个时长或 >250ms 动画违反令牌纪律；壳内出现硬编码色值违反颜色契约 |
| 折叠与阈值契约 | NavRail 200↔48px、InfoPanel 260↔48px；两颗折叠钮都在各自栏头（右栏收起后保留 48px 栏头，钮落在 12 + 24 + 12 里居中，仍点得到）；`<960px` 窗口宽度自动收起 InfoPanel（8px 迟滞：收起阈值 960px、展开阈值 968px）；手动点击走 `InfoPanel.ToggledManually` 置手动覆盖，直到窗口宽度穿越回 threshold+8px 才重新接管 | 无迟滞会在阈值边界抖动；手动覆盖被自动逻辑覆盖会让用户失去控制感。右栏曾收成 0px，钮会随面板消失，只能挂到标题栏（2026-10-27 按用户要求统一回各自栏头，收起终值改 48px） |
| 无跨层 `x:Bind` 链 | `{x:Bind Playlists.ViewedPlaylist.Queue}` 这类两层以上链式绑定会让 XamlCompiler 报 WMC9999 崩溃；只绑一层或在 code-behind 赋值 | 跨层 `x:Bind` 链触发 XamlCompiler 内部错误，构建直接失败 |
| 动效纪律：单一驱动源 + 防叠加 | 所有动画使用 `MotionTokens.Fast/Normal/Slow`；无循环；无 >250ms；动画启动前先 `_storyboard?.Stop()` + `Completed` 回调用 `ReferenceEquals` 守卫防止旧回调干扰 | 不做防叠加会导致连续快速操作（如折叠 5 次）动画堆积、抽搐、终态不对 |

| **Phase 23 新增（2026-10-28 实现完成；2026-11-02 验收通过）** | | |
| 频谱生命周期与暂停守卫 | `SpectrumView` 在 Loaded 订阅 `CompositionTarget.Rendering` / `Player.PropertyChanged`，Unloaded 对称退订；只逐帧插值 Height 并同步 Top，不逐帧建柱/画刷，尺寸重布局须防非正柱宽 | Paused/Stopped 目标归 2px，Loaded 非 Playing 不读旧数据，SpectrumData 仅 Playing 更新，防晚到数据抬柱；紫/蓝/绿/彩虹是复用 WPF 定义的 Phase 23 可视化配色特例，不扩散到普通控件 |
| EQ 实时快照、预览与保存隔离 | 打开时深拷贝实时 `IPlaybackService.EqualizerConfig`，不由磁盘 LoadAsync 覆盖；预览只写 service，以壳 `PreviewChanged` 更新高亮；未保存关闭恢复实时快照；完整配置保存成功才同步 `Player.EqualizerEnabled` | **计划原预览/取消 VM setter 写法错误：会下发并落盘**，当前已修正，预览与取消不写 VM（VM 原值一直未变）。保存 await 前冻结全部值；保存中禁止编辑/重复保存/ESC/主窗清理；失败留窗、内联报错并写 AppLog。保存后 VM setter 可能再发同值持久化，不宣称只写一次；失败/慢存储竞态未动态验收 |
| 同一播放服务贯穿构造链 | App 解析 `IPlaybackService` → `MainWindow(vm, settings, playback)` → `PlayerBar(player, playlists, playbackService, settings)` → EqualizerDialog | 不得在壳中新建第二份播放服务，否则预览与实际输出脱节；EQ 由底栏独立管理弹窗、防重复打开并退订事件，不属于通用 DialogService 宿主 |
| **Phase 22 新增（WinUI 功能层契约）** | | |
| 异步文件对话框 | `IFileDialogService` 三个方法返回 `Task`；WPF 实现同步弹框后 `Task.FromResult`，WinUI 用 picker + `InitializeWithWindow`。取消/失败一律空集合或 null | 同步接口驱动 WinUI 异步 picker 会在 UI 线程死锁；Core 不得出现 WinUI 类型 |
| 窗口几何单位 | WinUI 的 `AppSettings.WindowLeft/Top/Width/Height` 存**物理像素**；只在 `OverlappedPresenterState.Restored` 时保存；中心点不在任何 `DisplayArea` 内则主屏居中。**实现偏离**：`DisplayArea.FindAll()` 在本机 WinAppSDK/CsWinRT 运行时枚举时抛 `InvalidCastException`，改用同语义的 `DisplayArea.GetFromPoint(center, None)` + `WorkArea` 包含判断 | 与 WPF 的 DIP 语义不同，但两壳数据目录分开，不共享 settings.json；中心点落在多显示器间隙时回落到主屏居中 |
| 日志出口 | `%LOCALAPPDATA%\D-player-winui\logs\app.log`，1 MiB 轮转到 `app.log.1`；IO 失败静默；记录启动、恢复跳过、picker 跳过、`PlaybackError`、未处理异常与几何失败 | 日志是排障出口，不是用户提示；代理验收不得读写该目录 |
| 二次关闭 | WinUI 用 `_cleanupCompleted`：清理完成前二次关闭继续取消；清理完成后自己的 `Close()` 放行 | WPF 同形缺陷未修，两壳在此处不对称，单独拍板 |
| 对话框宿主 | 所有 `ContentDialog` 经壳内 `WinUiDialogService`；`IsOpen` 供空格守卫判断 | 不让 Core VM 驱动 UI 提示 |
| TrackList 当前曲标记只在播放歌单上显示 | `TrackList.UpdateRowMarker`：`ViewedPlaylist.IsActivePlaylist && index == CurrentIndex`；`ContainerContentChanging` + `CurrentIndex`/`IsActivePlaylist` 变化时重画 | 切到别的歌单查看时，该歌单的 `CurrentIndex` 只是本地光标，不代表出声；不做 `IsActivePlaylist` 守卫会让 ▶ 与音频脱钩（与 WPF `PlaylistView.RefreshCurrentIndicator` 同纪律） |
| WinUI 运行期日志只走 `AppLog` | `SettingsDialog` / `PlayerBar` 的异常分支；壳内不得再出现 `Debug.WriteLine` | WinExe 没有控制台/调试器时 `Debug.WriteLine` 不可见，等于丢失排障信息；`AppLog` 统一落 `%LOCALAPPDATA%\D-player-winui\logs\app.log` |
| TrackList 表头与行的左右内边距必须同值 | `TrackList.xaml` 的表头/工具栏 `TrackListHorizontalPadding` + `TrackListItemStyle` 的 `Padding` | 表头有 12px 内边距而行容器 `Padding=0` 时，行内容比表头宽 24px：标题列左移 12px、艺术家/时长列右移 12px（2026-10-24 用户报告，真机 UIA 量过四列边界） |
| TrackList 行尾移除必须确认后走 `RemoveTrackCommand` | `TrackList.RemoveTrackButton_Click`：按 Track 引用定位索引 → `ShowConfirmAsync("移除曲目", …)` → 确认后执行；`TrackList_DoubleTapped` 先排除 Button 来源 | 与 WPF `PlaylistView.RemoveButton_Click` 同语义。Track 是 record，`Queue.IndexOf` 会把重复路径的占位曲认成同一个，必须按引用身份定位；未确认就删会让单击误删。确认框默认焦点在「取消」 |
| 滑块拖动提示必须用用户单位 | WinUI `PlayerBar` 构造时给 `PositionSlider` / `VolumeSlider` 挂 `ThumbToolTipValueConverter`：进度 → `mm:ss`（≥1 小时为 `h:mm:ss`），音量 → 整数百分比 | WinUI `Slider` 内置 Thumb tooltip 默认直接显示原始 `Value`（0..1 小数），与进度条/音量条语义不符（2026-10-27 用户报告）。转换器只改提示文本，不碰绑定值、拖动/单击/键盘提交路径 |
| 窄窗悬停音量弹层不得用 `PointerExited` 驱动关闭 | WinUI `PlayerBar.UpdateVolumeFlyout`：横向音量条收起时悬停静音钮弹纵向 Slider；`GetCursorPos` + `ClientToScreen` 判断指针是否仍在钮上，弹层内部用 `PointerEntered/Exited` 维护 `_volumePopupHover` | `ShowAt` 之后 WinUI 立刻给锚点补一发 `PointerExited`（2026-10-27 实测 hover-debug.log），按它关弹层会在 250ms 内被收掉，用户根本拖不到滑块 |
| 静音钮不得用 `Button.Flyout` 承载音量弹层 | WinUI `PlayerBar` 构造时 `MuteButton.Flyout = null`，并设 `VolumeFlyout.OverlayInputPassThroughElement = MuteButton`；弹层只在横向音量条收起时由 `UpdateVolumeFlyout` 调 `ShowAt(MuteButton)` 打开 | Button 自带 Flyout 在点击/键盘激活时**无条件打开**，绕过窄窗判定——2026-10-29 用户实测宽窗点静音也弹层。弹层打开时 light-dismiss 覆盖层又会吞掉锚点点击（点了不静音、弹层关了又被定时器拉起），穿透后点击可切换静音且弹层保持。点击/空格/回车只切换静音，弹层入口是悬停 |
| 设置内带尾部数值的滑块不显示拖动提示 | `SettingsDialog.xaml` 三个 Slider 设 `IsThumbToolTipEnabled="False"`；音量数值列固定 `48px` 右对齐 | 尾部已有用户单位读数时再弹原始 `0..1` 提示是冗余；`Auto` 列会随 `"99%"→"100%"` 变宽挤压滑块，造成拖到 100% 时回跳（2026-10-29 用户报告） |
| 设置对话框必须启用模板垂直滚动 | `SettingsDialog.OnLoaded` 取 `GetTemplateChild("ContentScrollViewer")`，设 `VerticalScrollBarVisibility/VerticalScrollMode=Auto` | ContentDialog 模板默认禁用垂直滚动；窗口高度低于内容高度时底部被裁且无法滚动（2026-10-29 用户报告）。模板部件名依赖 WinUI 2.3.9 的 ContentDialog 模板 |

| **Phase 24 新增（音乐库，2026-11-02）** | | |
| 隐藏库播放队列**不得**进入 `Playlists` 集合 | `PlaylistsViewModel._libraryPlayback` + `LibraryPlayback` 投影；`QueueState.LibraryPlayback` 独立字段 | 侧栏拖拽重排按 `ListBox` 索引调用 `MovePlaylistCommand`，集合里多一个隐藏项会让索引与歌单错位（重命名/删除同理）；它也不该被写进快照的可见歌单数组。库队列只靠 `CurrentPlaylistId` 解析，`ViewedPlaylist` 永远只解析可见歌单 |
| `LibraryViewModel → PlaylistsViewModel` 只有一个方向、一个入口 | `LibraryViewModel.PlayAlbumAsync/PlayArtistAsync/PlayAlbumTrackAsync` 只调用 `PlaylistsViewModel.PlayLibraryTracksAsync(tracks, index, contextName)` | 库 VM 不直接碰 `IPlaybackService`，否则会出现两条并发播放/指针路径；`PlaylistsViewModel` 反过来完全不认识 `LibraryViewModel`（无循环依赖）。新增库播放入口必须复用这条方法 |
| 壳级导航状态归 `MainViewModel`，并持久化库页签 | `IsLibraryViewActive` + `ShowLibrary(LibraryPage)` / `ShowPlaylist()`；`AppSettings.LibraryViewActive/LibraryViewPage/LibraryViewArtistName/LibraryViewAlbumTrackPath`；`MainViewModel.RestoreLibraryView` / `CleanupAsync` | View 不保存"当前库页签"；关闭时由 MainViewModel 记录，启动在库缓存水化后恢复专辑/艺术家详情（找不到回落列表页）。`IsLibraryViewActive` 置 true 时必须清空 `Playlists.ViewedPlaylist`（`OnIsLibraryViewActiveChanged`），否则 `Hydrate` 选中的第一个歌单会与库页同时高亮；启动恢复不走点击路径，侧栏还要监听 `IsLibraryViewActive` / `Library.Page` 补亮「艺术家/专辑」节点（搜索态保持来源节点）。点歌单（含已选中歌单的鼠标按下路径）必须调 `ShowPlaylist()` 才能回到队列，`SelectionChanged` 对同项不触发。回归：`PlaybackResumeTests.InitializeAsync_RestoresLibraryAlbumDetailNavigation` / `InitializeAsync_RestoresLibraryView_ClearsViewedPlaylist` / `CleanupAsync_PersistsLibraryNavigationState` |
| 不可用库根是 **Core 扫描契约**，不得用"空结果 + 有缓存"猜 | `ILibraryScannerService.ScanFolderWithStatus` 返回 `ScanAvailable` / `ScanUnavailable`；`LibraryViewModel` 据 `ScanUnavailable` 跳过该根的缓存写入 | `ScanFolder` 会吞 Unauthorized/IO 异常并返回空集合，把它当成"文件全删了"会清空离线盘的 `library-cache.json`。新增加固逻辑（手动刷新、文件夹歌单同步）也应给出/使用同一个状态，而不是各自猜 |
| 库根规范化规则只有一份，读取时统一规范化 | `LibraryPathNormalizer.Normalize/NormalizeMany`（`GetFullPath` + 去尾分隔符 + `OrdinalIgnoreCase` 去重）；设置存档对既有根原样回显/保存，`LibraryViewModel` 读取设置后统一 `NormalizeMany`，对话框添加新根时也走 `Normalize` | 设置对话框不重写用户已配置的既有字符串；规则若分散到多处，同一目录会以不同字符串重复入库（嵌套根去重的验收项就靠这条） |
| 专辑身份 = `(NormalizedAlbum, 专辑文件夹)`（碟子文件夹上提一层），艺术家列表独立按 `Track.Artist` 建 | `LibraryIdentity.AlbumOf` + `LibraryIdentity.NormalizeAlbumTitle` + `LibraryGrouping.ArtistBucket` | 合辑的逐曲 Artist 不同且没有共同 AlbumArtist 时，不能靠 Artist 分组；同名不同文件夹保持分开；贡献合辑的每位艺术家仍保留自己的艺术家页，混合专辑显示「多位艺术家」。Disc N / CD N 等命名的多碟子文件夹、平铺 `DISCNUMBER` 标签与末尾显式 `[Disc N]` 等后缀均归并（Phase 27/33）；非标准自定义分卷命名仍保持原样以防误并（已知限制） |
| 库封面惰性、专辑网格非虚拟化 | `LibraryViewModel.EnsureCoverAsync`（按专辑首曲、`SemaphoreSlim` 串行）+ `LibraryView` 的 `WrapPanel` | 扫描时批量读封面会让整个库的字节数组常驻内存；虚拟化是独立 UI 子系统，Phase 24 明确不做（设计 §9 已登记为已知限制） |
| 详情曲目 ▶ 只在库播放队列为当前上下文且路径匹配时显示 | `LibraryView.RefreshTrackIndicator` 订阅 `Player.CurrentTrack` / `Playlists.IsLibraryPlaybackActive`；行模板 `PART_Marker` | 不能用查看中的专辑/歌单推断播放归属；库队列隐藏后只靠 `CurrentTrack + IsLibraryPlaybackActive` 判断，避免在可见歌单播放同名文件时误亮库详情。容器由生成器重建后必须重画 |
| 断点续播恢复库/文件夹队列曲目时，必须为缺失封面补读一次 | `PlaylistViewModel.EnsureAlbumArtAsync` + `MainViewModel.RestoreLastPlayedAsync` | 库缓存 `LibraryCacheEntry` 不含 `AlbumArt`，`Hydrate` 的库队列与文件夹歌单回填后封面为 null；恢复直接 `LoadAsync` 会让 `TrackInfoView` 在重启后永远没有封面。恢复前只对缺失封面补读一次并合并进队列曲目；普通歌单已读完整元数据，不重复读盘。回归：`PlaybackResumeTests.InitializeAsync_RestoredLibraryTrackWithoutAlbumArt_ReadsCoverFromFile` |
| WinUI 壳不实现库 UI，但 Core 公开面变了仍必须过门禁 3 | `LibraryViewModel` / `LibraryArtist` / `LibraryAlbum` / `LibraryPage` / `LibraryPathNormalizer` / `LibraryScanResult` / `ILibraryScannerService.ScanFolderWithStatus` / `QueueState.LibraryPlayback` / `MainViewModel` 构造参数 / `PlaylistsViewModel` 新成员 | WinUI 壳解析 `MainViewModel` 与 `PlaylistsViewModel`；Core 构造签名或接口变化时门禁 1/2 全绿而壳可能编译不过。Phase 24 的 `-Full` 门禁 3 就是这条的实测 |
| 设置保存后的库刷新以**库根集合是否变化**为前提 | `LibraryViewModel.RefreshIfRootsChangedAsync` + `PlayerBar` / `MainWindow` / `LibraryView` 三个设置保存调用点 | 频谱/音量保存不应触发整库扫描与封面重建；手动刷新仍用 `RefreshAsync` 强制重扫。回归：`LibraryViewModelTests.RefreshIfRootsChangedAsync_SameRoots_DoesNotScan` / `..._ChangedRoots_Scans` |
| 启动内容在初始化完成前不得显示 | `MainViewModel.IsInitialized` + `MainWindow.xaml` 包裹 PlaylistView/LibraryView 的 Grid | 否则窗口先以 `IsLibraryViewActive=false` 渲染歌单，再切到恢复的库详情，出现可见闪烁。`InitializeAsync` 在 `finally` 置 true（异常也解除隐藏）。回归：`PlaybackResumeTests.InitializeAsync_SetsIsInitialized_AfterRestore` |
| 测试计数口径：**总数 453 = 447 默认 + 6 音频** | `Tests/D-player.Tests.csproj` + `verify-gates.ps1` 的 `Category!=AudioDevice` | 2026-12-18 Phase 33 及后续状态行优化实测：默认 **447** 通过、0 失败、0 跳过（Phase 33 新增 9 条 + 状态行子页收起 2 条）；`Category=AudioDevice` **6** 通过。历史：Phase 32 默认 436、Phase 31.1 默认 409、Phase 31 默认 401、Phase 30 默认 363、Phase 29 默认 337、Phase 27 默认 310、Phase 26 294、Phase 25 283、Phase 24 228 保留为历史读数。引用"447"时必须说明它是**默认门禁**（不含音频）而不是总数 |

| **Phase 29 新增（非音频现代化，2026-11-12）** | | |
| `RootGateRegistry` 引用计数归零后回收，正常退出必须 `Release`、取消等待者不得 `Release` | `Services/RootGateRegistry.cs`；`LibraryRootScanner` 实例持有（DI Singleton） | `Users` 统计持有者与等待者；`Release`/`Dispose` 在 registry 锁外执行。同根串行依赖 `ILibraryRootScanner` 为 Singleton；若改 Transient/Scoped，跨实例串行性会丢失（回归：`LibraryRootScannerTests`） |
| `JsonFileStore` 统一读与原子写；settings 也走 tmp+Move | `Services/JsonFileStore.cs`；三个 Json 服务保留各自 `SemaphoreSlim` | 原子写失败保留旧文件并尽力删除 tmp；Windows 覆盖被锁文件时 settings 异常类型由 `IOException` 变为 `UnauthorizedAccessException`（当前调用方宽泛捕获）。`JsonFileStore` 不持锁，读-改-写仍在各服务锁内 |
| 三个 Json 服务的 `JsonSerializerOptions` 必须保留 `TypeInfoResolver = DPlayerJsonContext.Default` | `Services/DPlayerJsonContext.cs`；三个 Json 服务 | 删掉 resolver 会静默回退反射元数据；parity 测试只覆盖 context 本身，不覆盖服务接线，改 options 时要重跑 JSON 往返 |
| `LibraryScanResult` 是 closed 层级；`LibraryNavigationSnapshot` 是 union | `ScanAvailable` / `ScanUnavailable.Instance`；`ArtistsNavigation` / `AlbumsNavigation` / `ArtistDetailNavigation` / `AlbumDetailNavigation` | 导航 union 无旧 record 的值相等语义；不要对快照做 `==`/字典键。union 探针的字面 snippet 需要 case 类型而非参数声明（CS1073），实际形状已编译通过 |
| 壳侧树查找/插入索引/Adorner 只有 `VisualTreeHelpers` 一份 | `Views/Controls/VisualTreeHelpers.cs`；四个 View code-behind | `FindAncestor` 必须处理 `Visual`/`Visual3D` 与 `ContentElement`（`Run` 会抛）；`FindChildByName` 保留根节点检查；`ComputeInsertIndex` 只依赖 `ListBox` + `Point` |
| `MainViewModel` 的 `IDisposable.Dispose()` 是无操作标记 | `MainViewModel : IAsyncDisposable, IDisposable` | 清理仍由 `MainWindow.Closing` 驱动；这个标记让同步 `ServiceProvider.Dispose()` 越过 async-only 实例，继续释放三个 Json 单例。不要把它改成第二次 `CleanupAsync` |

| **Phase 25 新增（搜索与实时监听）** | | |
| 音乐库与文件夹歌单共用同一套根扫描事务 | `ILibraryRootScanner.ScanAsync` + `LibraryScanLease`；`LibraryViewModel` 与 `PlaylistsViewModel` 都只经它读写 `ILibraryCache` | 同根枚举/差分/标签 fallback/原子保存必须串行；`JsonLibraryCache.LoadAsync/SaveAsync` 各自的锁不足以防止旧扫描后写覆盖新扫描。`TryEnterSave` 是撤销与保存准入的线性化点：撤销先赢则零写，准入先赢则必须完成该次保存。不得在 VM 里新增 `_cache.SaveAsync` 旁路 |
| 文件夹歌单成员差分以**队列路径集合 vs 最新成功 Entries** 为准 | `PlaylistsViewModel.ApplySnapshot`（Phase 25 重写） | 缓存表示"某根一次扫描的元数据"，不表示队列成员。用 `ComputeDiff.Added/Removed` 驱动队列会在库先更新共享缓存后漏增漏删；已有路径就地更新并保留 `AlbumArt`，删除/追加保持队列顺序 |
| 搜索是瞬态 UI 状态，查询词/结果不持久化 | `LibraryViewModel.SearchQuery/SearchResults/SearchMessage`；`CaptureNavigation()` 解析搜索前快照 | `AppSettings` 不新增搜索 schema；关闭时若停在 Search，只保存来源页/艺术家/专辑路径。搜索页返回、清空、侧栏切出都必须恢复或显式进入非搜索页；结果详情返回不复活旧查询 |
| 四类版本各管一种失效，不互相混用 | 根代际（`RootEpoch`）、扫描代（`Generation`）、查询版本（`_queryVersion`）、库数据版本（`_libraryVersion`） | 根移除不能用查询版本代替；库更新不能用根代际代替。晚到的扫描/查询结果在**投递前与 UI 回调内**都要复核；旧库版本的查询结果只能标脏重算，不能直接发布 |
| 监听只由 WPF 显式启动，关闭时必须可等待排空 | `MainWindow.Loaded` → `Library.StartMonitoringAsync`；`MainWindow.Window_Closing` 双阶段守卫 + `Library.CleanupAsync`/`Playlists.CleanupAsync` | 构造/DI 解析 watcher 不得访问文件系统；WinUI 共用 `MainViewModel.InitializeAsync` 不启动 watcher。关闭顺序：解绑/释放 watcher → 取消生命周期 → 调度器 Stop（等已准入保存）→ 等初始化/监控/封面任务；清理后禁止 UI 发布与写盘 |
| 监听删除/改名不改变已建立的库播放队列 | `LibraryViewModel.RunRefreshBatchAsync` 只更新库根快照/分组；`PlaylistsViewModel.PlayLibraryTracksAsync` 只在用户激活时重建队列 | 删除当前播放文件不主动 `Stop/Pause/Unload`；队列缺项沿用 `PlayTrackAtAsync` 最多三次失败跳过。搜索播放按最新专辑+路径重定位，找不到只提示，不改队列 |
| 搜索/监听失败只更新状态行，不新造播放错误通道；子页面无异常时自动收起底部状态行 | `_scanUnavailableRoots` / `_watchUnavailableRoots` / `_cacheWriteFailedRoots` 三组集合 + `StatusText` / `HasStatusText` | 三类失败分别保留，不能用一次扫描的清零覆盖另一类；watcher 失败由手动刷新/根变化重试，不做高频重连；缓存写失败保留内存结果。仅在 `Artists` / `Albums` 总览页拼入全库总计数，详情与搜索子页无异常时 `StatusText` 为空且 `HasStatusText == false`（底部 `TextBlock` 自动 `Collapsed`），有异常时仍保留异常段展示 |

| **Bug 修复新增（TrackEnded 抢播，2026-10-24）** | | |
| `PlaylistViewModel.HandleTrackEnded` 必须以 `IsActivePlaylist` 守卫 | `D-player.Core/ViewModels/PlaylistViewModel.cs` 的 `HandleTrackEnded` 入口 | `IPlaybackService` 是全局单例，所有歌单 VM 都订阅 `TrackEnded`。没有守卫时，曲目自然播完会让每个歌单都改自己的 `CurrentIndex` 并调用全局 `LoadAsync/Play`，最后完成者抢走播放（Phase 22 冒烟实见非查看歌单 "1" 抢播）。回归：`TrackEnded_WhenPlaylistIsInactive_DoesNotAdvanceOrPlay` / `TrackEnded_RepeatOne_WhenPlaylistIsInactive_DoesNotReplay` |
| `PlaylistViewModel.PlayTrackAtAsync` 开始播放前必须把 `Container.CurrentPlaylistId` 指向自己 | 同一方法的 `_playToken` 抢占之后、`CurrentIndex = index` 之前 | 双击入口与"无已加载曲目时的首播"（`ViewedPlaylist.PlayCurrentCommand`）仍可从非当前歌单直达播放（上一首/下一首已改绑 `CurrentPlaylist`，见下一行）。不同步指针 → ▶ 标记留在旧歌单，且下一次 `TrackEnded` 会推进旧歌单。自动推进时 Id 相同，不产生额外通知/写盘。回归：`PlayTrackAt_FromViewedNonPlayingPlaylist_ClaimsCurrentPlaylistId` |
| 上一首/下一首绑定 `Playlists.CurrentPlaylist`，不绑 `ViewedPlaylist` | WPF `Views/Controls/PlayerBar.xaml` 两个 Command 绑定；WinUI `PlayerBar.SyncTransportVisuals` + `Prev/NextButton_Click`；Core `PlaylistsViewModel.CurrentPlaylist` | 双指针模型：切查看不打断播放，只有双击跨歌单切换音频。绑查看项会在新导入歌单 `CurrentIndex = -1` 时让按钮变灰（2026-10-24 用户冒烟发现），且按键会作用于未播放队列。`CurrentPlaylist` 在 CurrentPlaylistId 或集合变化时发 PropertyChanged；`▶` 的无曲回退仍用 `ViewedPlaylist.PlayCurrentCommand`（无音频可打断） |
| **Phase 26 新增（库 → 歌单）** | | |
| 库 → 歌单的新建路径不得设置 `ViewedPlaylist` / `CurrentPlaylistId` | `PlaylistsViewModel.CreatePlaylistWithTracks` + `LibraryViewModel.AddTracksToNewPlaylist` + 单测 | 一旦设置，库视图下侧栏会出现高亮歌单（Phase 25 侧栏/库高亮同步的回归点）。新建只创建并追加，不切换查看/播放指针 |
| 库视图 `ContextMenu` 必须显式使用本地样式（`LibraryContextMenuStyle`） | `Views/Controls/LibraryView.xaml` 五个 `ContextMenu`；`Themes/Controls.xaml` 的全局 `MenuItem` 模板不含 Popup/图标列 | 依赖全局隐式样式会退回系统默认模板，出现白色图标栏遮住「加入歌单…」文字（Phase 26 手测发现）；本地模板只保留 `Border + ContentPresenter` |
| **Phase 31 新增（输出设备切换与防误外放，2026-12-15）** | | |
| `OutputDeviceError` 与 `PlaybackError` 必须保持分离 | `IPlaybackService.OutputDeviceError`、`NAudioPlaybackService`、`MainWindow.HandleOutputDeviceError` | `PlaylistViewModel.PlayTrackAtAsync` 依赖 `LoadAsync` 对损坏/缺失源文件抛异常并连跳 3 首，且 WinUI `AppLog` 订阅 `PlaybackError`；若将输出设备错误混入 `PlaybackError` 并弹窗会打坏坏文件跳曲逻辑。设备离线或断开仅走 `OutputDeviceError` 弹 `ConfirmDialog("音频输出", ...)`，且由 `MainWindow._isShowingOutputError` 防重入堆叠 |
| 严格防误外放：指定设备离线/不存在绝不回退默认输出 | `WasapiAudioOutputFactory.CreateSelectedDeviceOutput`、`NAudioPlaybackService.BuildChain` / `SwitchOutputAsync` | 指定设备 `Exists && IsActive` 不成立或打开失败时直接抛 `AudioOutputUnavailableException`（`LoadAsync`/`SwitchOutputAsync` 转安装 `Output == null` 无输出待命链），绝不回退到 Windows 默认设备出声；`LoadAsync` 阶段静默待命不弹窗，直到用户点 `▶`、`SwitchOutputAsync` 切向离线设备或播放中途断线才触发 `OutputDeviceError` |
| `WithDefaultDeviceStreamRouting()` 必须用 `BuildAsync()` | `WasapiAudioOutputFactory.MmDeviceWasapiOutputBackend.CreateDefaultRoutingOutput` | NAudio.Wasapi 3.3.0 在启用流路由时同步调 `Build()` 会直接抛 `InvalidOperationException`；生产热切/装载走 `Task.Run`（MTA），若从 STA 线程直接调用需卸载到线程池等 `BuildAsync()`，防止潜在 COM/同步上下文死锁 |
| `DisposingDeviceWavePlayer` 必须随 `Dispose` 同步释放外部 `MMDevice` | `WasapiAudioOutputFactory.DisposingDeviceWavePlayer` | NAudio.Wasapi 3.3.0 的 `WasapiPlayer.Dispose()` 不释放外部传入的 `MMDevice`；包装器必须先停/释放 `_inner` 再释放 `_deviceHandle`，避免反复热切积累原生 COM RCW 泄漏 |
| `PlayerViewModel` 构造期捕获 UI `SynchronizationContext` 封送 `SelectedDeviceChanged`，`_disposed` 拦截晚到回调 | `PlayerViewModel.HandleSelectedDeviceChanged` / `CleanupAsync` | 后台线程切换时（如工厂刷新设备友好名）不得直接从工作线程改写绑定属性；`CleanupAsync()` 置 `_disposed = true` 后，UI 队列中已排队的晚到封送回调不得再改写属性（回归：`SelectedDeviceChanged_FromBackgroundThread_MarshalsOntoCapturedSynchronizationContext`） |
| `SettingsDialog.Show` 必须在模态窗关闭后（`ShowDialog() == true`）才异步触发 `ApplyDialogOutputDeviceAsync`；离线设备打开保存不冲掉偏好 | `Views/Dialogs/SettingsDialog.xaml(.cs)`、`PlayerBar.SettingsBtn_Click`、`MainWindow.MainWindow_KeyDown` | 关窗前触发切流若遇新选设备离线，错误框会与正在关闭的设置窗争夺 Owner；保存时若加载失败或当前选中的离线项为 `"{Name}（未连接）"`，保留原 `PreferredDeviceId` / `PreferredDeviceName`，修改音量/频谱/库目录不冲掉离线偏好 |
| `PlayerBar` 三档窄窗阈值（`810` / `685` px）与 `< 685px` 悬浮音量胶囊（Phase 31 / 31.1） | `Views/Controls/PlayerBar.xaml(.cs)`、`Themes/Controls.xaml` | 居中传输组宽固定 272px；`<810` 缩音量条到 56px 与按钮间隙 2px，`<685` 隐藏内嵌音量条仅留 `MuteButton` 保证 `MainWindow.MinWidth="600"` 下底栏零重叠；`<685px` 悬停 `MuteButton` 向上打开透明防断触 `VolumePopup`（`180ms` 移出防抖 + 拖拽锁 + 宽窄窗滚轮 `±5%`；不设原生 `ToolTip` 防止悬停气泡遮挡浮层，并在宿主窗口失焦/拖窗/最小化/拉宽/`Esc`/互切菜单及 `Unloaded` 时立即关闭并退订） |
| `PlaylistView` 工具栏恒定展开阈值（`>= 456px`）与防抖三态切换（Phase 31.2） | `Views/Controls/PlaylistView.xaml(.cs)` | 首次于 `ToolbarActionsPanel.ActualWidth > 0`（初始完整态）测算单行展开所需宽度并下限保底 `456px`，之后仅对比 `ToolbarActionsPanel.ActualWidth` 切分 `Expanded` / `CompactSingleRow`（`>= 156px`）/ `CompactWrapped`（`< 156px`），禁用收缩后 `DesiredSize` 反向重算以防临界抖动；按钮改右外边距保证折行第二行首枚严格左对齐（`X=0`），`ClearQueueButton` 内联样式必须保留 `BasedOn="{StaticResource {x:Type Button}}"` 防纯图标态回退原生白底及失去 `DangerHover` |
| **Phase 32 新增（WASAPI Exclusive 独占音频输出，2026-12-17）** | | |
| 严禁独占失败静默降级为共享模式 | `WasapiManagedWavePlayer.Init`、`NAudioPlaybackService.OutputSwitching.cs` | 独占 `Init` 遇占用（`0x8889000A`）、未允许独占（`0x8889000E`）、采样率/声道不支持（`NotSupportedException` / `0x88890008`）或设备断开（`0x88890004`）时，仅在三档独占同步策略内重试，仍失败必须抛中文 `AudioOutputUnavailableException` 并停留在原进度，绝不悄悄切回共享重采样；`IsOutputSetupException` 必须包含 `NotSupportedException` 与 `ArgumentException` 以免误触发 `PlaylistViewModel` 坏文件连跳 3 首 |
| 独占格式协商零分配 + 5 档高位深（含 `32i`/`24in32`）+ `Read(Span<byte>)` | `D-player.Core/Services/ExclusiveWaveFormatNegotiator.cs` | 锁定曲目原生采样率不重采样，用公开 `WaveFormatExtensible(rate, bits, ch, useIeeeFloat, validBits, 0)` 按 `32f → 32i → 24in32 (sample24 << 8) → 24p → 16i` 探测（补齐 `NAudio.Wasapi 3.3.0` 缺失的 `32i` / `24in32`）；复用 `_sampleBuffer` 零每帧分配、量化前钳制 `[-1f, 1f]`/`NaN→0` 并按 `BlockAlign` 向下对齐；`>2ch` 不自动下混 |
| 独占暂停走软件静音门控，绝不直调 `WasapiPlayer.Pause()`；曲尾 EOF 先排空 1 块静音并归一化 NAudio `0x88890016` | `WasapiManagedWavePlayer` + `ExclusiveSilenceGateWaveProvider` | `NAudio.Wasapi 3.3.0` 的 `WasapiPlayer.Pause()` 保持 `IAudioClient.Start()` 但不写静音帧，硬件 DMA 会复读残音；暂停时设 `_silenceGate.IsPaused = true` 冻结上游并写全 `0x00` 帧稳住 DAC 时钟（`Stop()`/`Dispose()` 须在停/释内层后的 `finally` 再清门控）。另：`NAudio.Wasapi 3.3.0` 的 `WasapiPlayer.FillBuffer` 在 `Exclusive + EventSync` 读到曲尾 `0` 字节时误调 `ReleaseBuffer(0, Silent)` 抛出 `AUDCLNT_E_BUFFER_SIZE_ERROR (0x88890016)`；门控在首次上游 EOF 先补送 1 块整帧对齐全零静音让双缓冲最后 20 ms 尾音播完，且 `OnInnerPlaybackStopped` 仅当确认 `ReachedEndOfStream == true` 且为独占 `0x88890016` 时将其归一化为无异常正常曲尾停止（绝不吞掉曲中错误或 `0x88890004` 设备拔出） |
| 独占三档周期回退迁移订阅、`MMDevice` 读取周期必须用 `CreateAudioClient()` | `WasapiManagedWavePlayer`、`WasapiAudioOutputFactory.MmDeviceWasapiOutputBackend` | 独占统一附加 `.WithMmcssThreadPriority("Pro Audio")`，仅在 `0x88890020` / `0x88890016` / `0x88890011` 释放旧内层并保留同一 `deviceHandle` 依次回退 `EventPreferred(20ms)` → `EventDevicePeriod` → `PollingFallback(60ms)`，同时迁移 `PlaybackStopped` 订阅；读取 `DefaultDevicePeriod` 必须调用 `device.CreateAudioClient()`（访问过时的 `device.AudioClient` 会触发 `CS0618` 打破 0 警告门禁）；「默认 + 独占」经 `TryGetDefaultAudioEndpoint` 打开且绝不写回 `SelectedDeviceId` |
| 启动断点恢复传 `LoadAsync(track, attachOutput: false)` 实现零抢锁 | `IPlaybackService.LoadAsync`、`NAudioPlaybackService.BuildChain`、`MainViewModel.RestoreLastPlayedAsync` | 启动断点恢复仅打开解码源并 `Seek` 安装无输出待命链，绝不在用户未按 `▶` 时锁死系统声卡；首次按 `▶` 复用 `AttachOutputAndPlayAsync` 补挂输出；切歌前严格先 `old?.Dispose()` 释放上一曲采样率独占句柄再建新链 |
| `PlayerViewModel.Output.cs` 共享 `_deviceSelectVersion` 代际计数 | `D-player.Core/ViewModels/PlayerViewModel.Output.cs` | `SelectOutputDeviceAsync`、`SelectOutputModeAsync` 与 `ApplyDialogOutputDeviceAsync` 共享同一 `_deviceSelectVersion`，防止短时间跨设备和模式交错快速点击触发过期 `SwitchOutputAsync()`；共享模式下 `OutputDeviceToolTip` 与 `SampleRateText` 文案保持与 Phase 31 逐字一致，仅独占模式追加后缀 |
| **Phase 33 新增（音乐库多碟归并与分碟展示，2026-12-18）** | | |
| `JsonLibraryCache.LoadAsync` 按根目录校验 `"DiscNumber"` 属性键 | `D-player.Core/Services/JsonLibraryCache.cs` | 不得以整文件 `text.Contains("\"DiscNumber\"")` 粗判：当 `library-cache.json` 含多个根目录且仅其中一根已升级写出 `"DiscNumber"` 时，其余旧根仍需经 `JsonDocument.RootElement.TryGetProperty(key, ...)` 独立判定失效并触发一次性补读；`JsonOptions` 不忽略 `null` 值，新版写入后即使 `DiscNumber` 为 `null` 也会保留键名避免重复重扫 |
| 专辑详情 `AlbumTracksList` 启用 `GroupStyle` 后必须按 `LibraryAlbumTrackRow` 映射容器与下标 | `Views/Controls/LibraryView.xaml(.cs)` | 开启 `PropertyGroupDescription` 后，`ItemContainerGenerator.ContainerFromIndex(i)` / `IndexFromContainer` 与分组容器混算会错位或返回 `null`；`RefreshTrackIndicator` 必须遍历 `_albumTrackRows` 调 `ContainerFromItem(row)`，双击/`Enter` 必须传 `row.Index`，右键「加入歌单…」必须同时支持 `MediaTrack`（搜索结果）与 `LibraryAlbumTrackRow`（专辑详情） |
| `LibraryIdentity.NormalizeAlbumTitle` 剥离后缀必须保证前缀非空且保持 `AlbumKey` 不变量 | `D-player.Core/ViewModels/LibraryIdentity.cs`、`LibraryGrouping.cs` | 仅当末尾匹配显式括号/分隔符分碟后缀且截断后 `.Trim().Length > 0` 时剥离；`"Disc 1"`、`"[Disc 1]"`、`"Album One"` 等必须原样保留；`LibraryIdentity.AlbumOf(album)` 与每个成员曲目 `LibraryIdentity.AlbumOf(track)` 必须严格相等以保障刷新保选与重启导航恢复 |

**建议：** 这些不需要立即修，但**每次改相关代码时去注释里复习一遍**。

> **Phase 15 审计核对（M7）：** §5 全部契约与代码一致，无新增未登记契约。
>
> **Phase 20 审计复跑（最终修复波把 scan root 补到四个）：** `tools/coupling-audit/Invoke-CouplingAudit.ps1` 现在同时扫 `D-player.Core/<层>`、`D-player.WinUI/<层>`、`D-player/<层>` 与仓库根（**四个 scan root**；第四个是本波补的——Phase 20 把 WPF 壳的 `Services` 挪进仓库根下的 `D-player/` 之后，`D-player\Services\Win32FileDialogService.cs` 静默掉出了扫描集，而它在 Phase 20 之前是被收集的），DI 注册表也从 Core 下解析。复跑：`0 cycles` / **`0 violations`** / 无新增未登记契约。加第四个根**没有改动任何读数**：实测收文件数 73 → 74（增量正是那一个文件），完整输出逐字相同——那个文件里没有 `using DPlayer.*`，命名空间节点 `DPlayer.Services` 本就在集合里，M6 按规则排除接口实现类，40 行也够不到 M5 的 600 阈值。所以这条改的是**口径**：补的是一个收集回归，不是新发现的耦合。
>
> **读数纪律（比上面那个数字重要）**：`WinUI->Services : 1` **不是"新壳只带来一条层边"的测量结果，而是收集规则的产物**。`DPlayer.WinUI` 命名空间下的两个根级文件（`D-player.WinUI/App.xaml.cs`、`D-player.WinUI/MainWindow.xaml.cs`）从来不在扫描集里，而它们实际 import 的是 `DPlayer.Models` / `DPlayer.ViewModels` / `DPlayer.Configuration` / `DPlayer.Extensions` / `DPlayer.Services`——收进来至少要再多 4 条方向合法的层边。于是**真实层边数未知且高于 1**，报出的 1 只是下界；同理 `DPlayer.Services` 的 fan-in "6 → 7" 也只是"被收集的那部分"的读数。**盲区两面都得写明**：仓库根自己的根级 `App.xaml.cs`（命名空间 `DPlayer`，正是审计里的 `Root` 层）**是**被收集的（`Root->Configuration` / `Root->Extensions` / `Root->Services` / `Root->ViewModels` 四条层边就来自它），而 WinUI 壳根级那两个文件**不是**——差别不在"要不要收根级文件"，而在四个 scan root 里只有 `$RepoRoot` 这一个额外收了根级 `*.cs`。补齐它要改的是收集规则本身（M1/M3/M5 的口径会一起变，Phase 15 的基线要重算），属独立决策，不在本波。M6 在当时仍只报 `IAudioDeviceManager`、`IAudioOutputFactory` 两个已登记的预留 Stub（**已于 Phase 31 清零为 `none`，见 §4**）。M5 的两个 >600 LOC 文件现在显示为 `D-player.Core\ViewModels\PlaylistViewModel.cs`(755) 与 `…PlaylistsViewModel.cs`(875) —— 与 Phase 15 D5 观察项同源（单职责 cohesive，不拆分），搬家只改了路径。**审计脚本在 Phase 20 的搬迁后曾一度跑不出结果**（M2 的 BFS 撞到"被引用但未被扫描到"的命名空间 → `ContainsKey(null)` 抛；M6 读的注册表文件也已不存在），这是 P-5 裁定的直接后果，不是新发现的耦合。

---

## 6. Phase 15 审计结论

Phase 15 已完成，启动检查清单已并入 §5 / §7。当时结论为 0 环、0 层级违规、无必修项；原保留的 `IAudioDeviceManager` / `IAudioOutputFactory` 两项预留 Stub 已于 **Phase 31（2026-12-15）清零（`M6 = none`）**；`PlaylistViewModel` / `PlaylistsViewModel` 超过 600 行但单职责 cohesive，继续作为观察项不拆分。审计脚本与读数见 `tools/coupling-audit/` 与 Phase 15 / Phase 31 报告。

## 7. 不要做的事 🚫

- ❌ 重新引入未消费的预留 Stub 接口/空实现（如已退休的 `StubAudioDeviceManager` / `StubAudioOutputFactory`；Phase 31 起耦合审计 `M6` 应持续保持 `none`，新需求真正落地时再抽接口）
- ❌ 现在引入 MediatR / EventAggregator —— 现有直连事件完全够用；两个子 VM 通过 `IPlaybackService` 间接协作已足够解耦
- ❌ 用 `IPlaybackService.Stop()` 代替 `Unload()` 来"清空当前曲" —— 会重现已修复的 Bug（清队列后按 Play 重播刚才那首）
- ❌ 让 `PlayerViewModel` 与 `PlaylistViewModel` 互相持有引用 —— 直接违反 spec §2.1 硬规则，会让 MainViewModel Facade 倒退为转发层
- ❌ 在 `UpdateAsync` mutator 闭包内读 WPF DependencyProperty —— 见 §5 隐式契约
- ❌ **在 `Window_Closing` 内继续堆 await 而不用 cancel-and-close 模式**（Phase 4）—— 静默丢失后续写盘
- ❌ **写 inline `<Style TargetType="X">` 而不加 `BasedOn="{StaticResource {x:Type X}}"`**（Phase 4）—— 控件回退到 OS 原生外观
- ❌ **让 `IPlaylistService.LoadAsync` 抛异常** —— 应用启动崩溃；任何异常都该被 catch-all 捕获并 fallback 到 `new QueueState()`
- ❌ **把 `BorderBrush`/`Background` 等可能被 Style.Trigger 改的 DP 写成元素的 local attribute**（Phase 5）—— DP 优先级 `local > trigger setter`，触发器永远赢不了；默认值要放进 Style.Setter（commit `214d595`）
- ❌ **在 `MoveTracks` 或类似重排逻辑用 `Queue.IndexOf` / 默认 `HashSet<Track>` 找回原 Track 实例**（Phase 5）—— Track record 结构相等会塌陷重复占位；必须用 `ReferenceEquals` + `ReferenceEqualityComparer.Instance`
- ❌ **假定子元素 `Drop` 设 `Handled=true` 后父元素的清理代码会冒泡执行**（Phase 5）—— 不会；清 Adorner / IsDragOver 必须在每条 Drop 路径自己显式做（commit `a80afdd`）
- ❌ **把 OLE 类型（DataObject、DragEventArgs、AdornerLayer）下推到 VM**（Phase 5）—— View/VM 边界破坏；VM 失去单测能力，PlayerVM/PlaylistVM 拓扑也会被牵连
- ❌ **在 `Root_DragEnter` 仅看 `FileDrop` 存在就高亮**（Phase 5）—— 文件夹/非音频也会亮，与光标禁止图标冲突；高亮前必须 `FilterAudioPaths` 检查（commit `7af6bec`）
- ❌ **在 Services 层引用 `Views.Controls.DragDropExtensions`**（Phase 10）—— 音频后缀白名单已提取到 `Models.AudioConstants`；扫描服务必须用 `AudioConstants.Extensions` 而非 View 层的代理属性，否则破坏依赖方向
- ❌ **为 Phase 11 设置对话框加 SettingsViewModel** —— 仅 DefaultVolume 可编辑，对话框直接读写 ISettingsPersistence；Phase 12 音频设置有复杂交互时再加（Phase 13 频谱设置已加入对话框，仍直接读写 + 同步 PlayerViewModel，未引入 SettingsViewModel）
- ❌ **在 `PlayerViewModel.HandleSpectrumData` 里重做 FFT→bar 映射**（Phase 13）—— `SampleAggregator` 已输出 32 bars；VM 只做灵敏度增益 + 指数平滑。二次映射会 double-log 压缩频谱（commit `51a04c6`）
- ❌ **让 `SampleAggregator.SpectrumDataReady` 直接更新 UI 绑定属性**（Phase 13）—— 该事件在后台分析线程（Phase 30 前为音频线程）触发，必须经 `NAudioPlaybackService` 的 `_syncContext.Post` 封送到 UI 线程
- ❌ **在 `SettingsDialog.Save_Click` 用 `ConfigureAwait(false)`**（Phase 13）—— await 后要直接写 `PlayerViewModel` 属性同步频谱设置，离开 UI 线程会异常（commit `a76d92a`）
- ❌ **忘记在 `SpectrumView.Unloaded` 解绑 `CompositionTarget.Rendering`**（Phase 13）—— 全局渲染事件会持有控件引用导致内存泄漏
- ❌ **让 `EqualizerSampleProvider` 回到"音频 `Read` 里加锁 / 每帧重建 `BiQuadFilter` / 每帧重算窗表"的老路**（Phase 14/30）—— 锁会把 UI 阻塞面塞进音频线程，重建 `BiQuadFilter` 会重复分配并把系数缓存打散；Phase 30 的 `SetPeakingEq` 就地重算 + 预计算窗表/binning 是刻意选择。**注意：`SetPeakingEq` 本身就会清零 `x1/x2/y1/y2`（NAudio 3.3.0），"不重建即保留状态"是误记**，不要再以它为理由拒绝无锁下发
- ❌ **在 `NAudioPlaybackService` 里绕过 `_chainGate` 直接碰当前链 / 输出 / reader 字段**（新加传输命令也不例外）—— 会退回到"释放另一个正在使用或正在构建的链 → 异常冒进 async void"的崩溃面（与 §5 的播放链闸门条目同口径）；Phase 30 起装载重活由 `_loadGate` 串行化、在 `_chainGate` 之外完成，**不要在 `_chainGate` 内 await 或做 IO**
- ❌ **在输出类的 `PlaybackStopped` 回调（播放线程）里取 `_chainGate`**（Phase 19 起输出类为 `WasapiPlayer`）—— 持锁方可能正阻塞在输出类的 `Stop()` / `Dispose()` 上等待播放线程退出（`Dispose` 被随包 XML 文档明确标为 blocking；口径与 §5 播放链闸门条目一致），取锁即死锁
- ❌ **新增任何"主动停止播放"的路径时忘记置该链的 `StopRequested`**（Phase 30 起是每链标记）—— 曲尾 200ms 内的用户停止会被误报为自然播完，停止后自动推进下一首
- ❌ **让 `PlayerViewModel.HandleSpectrumData` 再次复制快照，或把同一份快照传给第二个消费者**（Phase 30）—— 聚合器每帧新建快照、VM 原地乘灵敏度属破坏性消费；重复消费会看到被改过的数据，而二次 `ToArray()` 会把每帧分配加回 UI 线程
- ❌ **在 Phase 29 之后重新引入 `PlaylistsViewModel` 的测试专用 Null Object 或 internal 2 参构造器** —— 已删除；测试用 NSubstitute 的公开 8 参构造器。给 `IPlaybackService` 加成员只影响生产实现与测试替身。
- ❌ **在 `EqualizerDialog.OnLoaded` 未抑制就填充预设下拉**（Phase 14）—— WPF ComboBox 向空集合添加首项会自动选中 index 0 并触发 `SelectionChanged`，打开即误 push 一次 Flat/禁用配置扰动播放中的 EQ
- ❌ **重新引入 emoji/字形图标**（Phase 16）—— 全应用统一走 `Themes/Icons.xaml` 矢量 `Path`；VM 层不得再出现图标字符串/Geometry（`VolumeIcon` 已移除）
- ❌ **从 `App.xaml` 移除 `Icons.xaml` 合并、或加图标不同步字典**（Phase 16）—— 转换器经 `Application.Current.FindResource` 取 Geometry，缺失会运行时抛异常
- ❌ **在 WindowStyle=None 窗口上漏配 WindowChrome / 漏给标题栏按钮 `IsHitTestVisibleInChrome=True`**（Phase 17）—— 拖动/双击最大化/点击行为损坏
- ❌ **把最大化边距改回"读窗口实际边界"实现**（Phase 17）—— 布局时序导致 right/bottom 留空（commit `d86694b`；用 WorkArea 偏移 + 隐藏边框厚度的常量式边距）
- ❌ **在 SeekBar 上用 XAML 属性挂接 `PreviewMouseLeftButtonDown`**（2026-10-05 修复）—— `IsMoveToPointEnabled` 的 Slider 类处理器会先消费事件，XAML 实例处理器被静默跳过导致单击跳转失效；必须 `handledEventsToo: true`（见 §5）
- ❌ **让 `UnloadCurrentTrack`（经 `ClearQueue`/`RemoveTrack`）无条件操作全局 `IPlaybackService`**（2026-10-05 修复）—— 只有 `IsActivePlaylist` 歌单才有权 `Unload()`，否则清空另一歌单会误停当前播放
- ❌ **为导入给 `PlaylistViewModel` 注入 `ILibraryScannerService`**（Phase 18）—— 追加路径复用既有 `DropExternalFiles`（服务层已过滤 + 逐个读元数据入队）；引入扫描服务会让歌单级 VM 背上容器级依赖，违反双 VM 互不持引用的既有拓扑
- ❌ **把库播放队列塞进 `Playlists` 集合（或让它出现在侧栏）**（Phase 24）—— 侧栏拖拽重排按 `ListBox` 索引映射到 `Playlists`，隐藏项会让重命名/删除/移动全部错位；库队列的唯一入口是 `PlaylistsViewModel.PlayLibraryTracksAsync`，唯一持久化位置是 `QueueState.LibraryPlayback`
- ❌ **在 `LibraryViewModel` 里直接调 `IPlaybackService` 播放**（Phase 24）—— 必须经 `PlaylistsViewModel.PlayLibraryTracksAsync`，否则会绕过 `CurrentPlaylistId`/`IsActivePlaylist`/`ViewedPlaylist` 的双指针语义，出现两条播放路径
- ❌ **把"扫描结果为空"直接当作"库文件已删除"**（Phase 24）—— 枚举失败（离线盘/无权限）与空目录必须分开：用 `ScanFolderWithStatus` 返回的 `ScanUnavailable` 跳过缓存写入，否则一次临时离线就会清掉 `library-cache.json`
- ❌ **在扫描阶段批量读取全部专辑封面**（Phase 24）—— 封面只在 tile/详情头部 `Loaded` 时按专辑惰性读一次；批量读取会让整个库的字节数组常驻内存
- ❌ **在 `LibraryViewModel` / `PlaylistsViewModel` 里直接 `_cache.SaveAsync`**（Phase 25）—— 所有根级缓存写必须经 `ILibraryRootScanner` 的同根事务；直接写会绕过保存准入与根锁，旧扫描可覆盖新快照
- ❌ **用 `ComputeDiff.Added/Removed` 直接驱动文件夹歌单队列增删**（Phase 25）—— 缓存不是队列成员列表；必须比较"发布时队列路径"与"最新成功 root snapshot entries"
- ❌ **把 `LibraryPage.Search`、查询词或搜索结果写进 settings/queue/cache**（Phase 25）—— 搜索是会话内瞬态；关闭时用 `CaptureNavigation()` 保存来源详情，启动只恢复原四页
- ❌ **在 watcher 构造函数/DI 解析或 WinUI 共用 `InitializeAsync` 中启动文件监听**（Phase 25）—— watcher 必须由 WPF 壳显式 `StartMonitoringAsync`；构造只保存服务，后台订阅由显式调用建立
- ❌ **不核对版本/`IsCurrent` 就发布晚到扫描或查询结果**（Phase 25）—— 根代际、扫描代、查询版本、库数据版本分别失效；UI 回调内也要复核，否则旧结果会覆盖新库或新查询
- ❌ **在库视图的「新建并加入」路径里复用 `AddPlaylistCommand`**（Phase 26）—— 它会设置 `ViewedPlaylist`，在库视图下重现侧栏高亮错位；必须走不设置的 `CreatePlaylistWithTracks`
- ❌ **让库视图右键菜单依赖 `Themes/Controls.xaml` 的全局 `MenuItem` 隐式样式**（Phase 26）—— 该模板不进入 ContextMenu 的 Popup，会退回系统默认模板并出现白色图标栏遮住文字；五个入口都必须显式套 `LibraryContextMenuStyle`
- ❌ **把导出入口放到侧边栏**（Phase 18）—— 侧边栏按钮作用于"选中项"，导出语义是"当前查看的歌单"（`ViewedPlaylist`），两个指针在键盘导航下可能不同步，放侧边栏会产生"到底导出哪个"的歧义
- ❌ **重新引入 `#pragma warning disable CS0618`（或任何抑制手段）来压 NAudio 的过时警告** —— 依赖已全部迁到 3.x 新 API，仓库当前 pragma 数为 **0**（`StubAudioOutputFactory` 已于 2026-10-06 收尾迁到 `WasapiPlayer`，经用户拍板；此前那条"不要顺手迁"的条目随迁移完成作废）。要压警告说明又用回了 legacy 类（`WasapiOut` 等），正确做法是改用 `WasapiPlayerBuilder → WasapiPlayer`（见 §5 输出工厂条目）
- ❌ **在 `PositionChanged` 回写里无条件写盘，或在断点恢复路径里调用 `Play()`**（2026-10-06）—— 前者每帧一次"读盘→改→写盘"（≈30Hz）持续打盘并与 `ISettingsPersistence` 的锁竞争；后者让应用**启动即出声**，违背断点续播"只就位、`▶` 才出声"的既定语义（契约见 §5 断点续播条目）
- ❌ **在 `D-player.Core` 里引用 WPF（`System.Windows.*` / `PresentationFramework` / `ICollectionView` / `CollectionViewSource`）**（Phase 20）—— Core 一旦被 UI 类型污染，"一份逻辑两套壳"就只剩一份壳能用；`SortedView` 之所以删掉而不是加 `#if`，就是为了不给这条留下缺口。要视图请回到壳里做
- ❌ **给 WinUI 壳做 UmaPlayer → D-player 的数据迁移**（Phase 20）—— `LegacyDataMigration` 只属 WPF 壳；跑两遍会把同一份旧数据搬进 `D-player` 与 `D-player-winui` 两个目录，此后两边互相看不见，用户以为"数据丢了"
- ❌ **让两个壳共用同一个数据目录**（Phase 20）—— 三个持久化服务的锁都是进程内的，跨进程没有任何协调；共用目录 = 后关的那个覆盖前一个的队列与音量快照
- ❌ **把 `D-player.WinUI` 加进 `D-player.slnf`**（Phase 20 的隔离决策）—— 那会让每次改共享层都付一次 Windows App SDK 的构建/restore 成本（首 restore 9 个子包、约 8.1 分钟、自包含输出巨大）。要纳入必须先单独拍板并接受成本；当前状态是"WinUI 无自动回归"，这条已知代价记在 §5 与对比材料里，不要靠"临时加进去又拿出来"来回摇摆
- ❌ **为壳新增一个"看起来一样"的 Core 并行 API**（Phase 20）—— `PlayIndexAsync` 的教训：它绕开 `PlayTrackAt` 里的 `_shuffleHistory.Clear()`，于是两壳同一个手势语义分叉。跨壳复用请走已有公开入口（如 `PlaylistsViewModel.HandleDoubleClickPlay`）；确实缺入口时，先让**两个壳都走新入口**再删旧的，别留两份
- ❌ **在壳的关闭路径上同步 `Dispose(ServiceProvider)`**（Phase 20）—— `MainViewModel` 只实现 `IAsyncDisposable`，同步 Dispose 抛 `InvalidOperationException`；WPF `App.OnExit` 那条是既有缺陷（要修请单独决策并**两壳一起**改，别把它复制进新壳）
- ❌ **用 `DWMWA_SYSTEMBACKDROP_TYPE` 断言 WinUI 的 Mica 是否生效**（Phase 20）—— 组合器挂载的 backdrop 不写这个 DWM 属性（实测恒为 0），照它判定会把已生效的材质判成"未挂载"。有效判据是"透明表面后的像素是否随窗外内容变化"
- ❌ **往 WinUI 根 Grid 或铺满容器上加不透明背景刷**（Phase 20）—— Mica 会整片被盖住，视觉退化成实色深色；这条约定和像素对照就在 `MainWindow.xaml` 顶部注释里
- ❌ **新增仓库根级工程却不补 `D-player.csproj` 的 glob 排除集**（Phase 20）—— 门禁会以重复类型或 `MC3074`/`CS0234` 炸掉；排除集与 `.slnf` 的隔离是一对，改一个要看另一个
- ❌ **在 WinUI 壳内写死十六进制色值 `#RRGGBB`**（Phase 21）—— 颜色必须走 `{ThemeResource …}` 引用 Fluent 主题资源；写死色值会让深色/浅色主题切换失效，且违反令牌化纪律（B5 清单项）
- ❌ **引入第四个动效时长或 >250ms 动画**（Phase 21）—— 令牌层只允许三档（Fast 100ms / Normal 150ms / Slow 200ms）；新增时长或超长动画会让动效节奏失控，违反"丰富但不烦人"的设计目标
- ❌ **在 WinUI 侧使用跨层 `x:Bind` 链**（Phase 21）—— `{x:Bind Playlists.ViewedPlaylist.Queue}` 这类两层以上的链式绑定会让 XamlCompiler 报 WMC9999 崩溃；只绑一层或在 code-behind 赋值
- ❌ **把折叠状态写进 `settings.json`**（Phase 21）—— 折叠/展开的默认态是展开（左栏/右栏），不持久化用户手动折叠状态；持久化需要新增 `settings.json` 字段，属功能面契约，本阶段（纯视觉打磨）刻意不做
- ❌ **在 WinUI 侧新增功能项**（Phase 21）—— 本阶段只做视觉与交互打磨，不加任何功能（排序、拖拽、频谱、EQ、设置、导入导出等全部留给后续功能阶段）
- ❌ **构造函数体不得解引用由对象初始化器赋值的成员**（Phase 21 起窗崩溃 `7324677` 引入、`bba9ad4` 修复）—— 对象初始化器在 ctor 体**返回之后**才执行：`new PlayerBar(_vm.Player) { Playlists = _vm.Playlists }` 的 ctor 体末尾已在订阅 `Playlists!.PropertyChanged`，此刻仍为 null → 起窗即 NRE（exit 0xC0000005）；`required` 只约束调用点、管不了 ctor 体内的时序，`!` 还压掉了本会报警的编译器警告。绑定源一律走构造参数，并在 `InitializeComponent()` 之前赋值（NavRail/TrackList/InfoPanel/PlayerBar 同形）
- ❌ **独占模式初始化失败时静默降级为 WASAPI 共享模式，或在启动断点恢复时提前打开 WASAPI 输出**（Phase 32）—— 独占失败降级共享违背直通初衷且误导用户；启动恢复不传 `attachOutput: false` 会在刚打开软件时抢锁导致后台浏览器/系统静音
- ❌ **独占模式暂停直调 `WasapiPlayer.Pause()`，或在 `MmDeviceWasapiOutputBackend` 里访问过时的 `MMDevice.AudioClient`**（Phase 32）—— 前者引发硬件 DMA 环形缓冲残音循环，后者触发 `CS0618` 破坏 0 警告门禁（必须用 `ExclusiveSilenceGateWaveProvider` 与 `device.CreateAudioClient()`）

---


## 8. 参考

- 当前架构与模块：[PROJECT.md](./PROJECT.md)
- 当前文档地图：[docs/README.md](./README.md)
- 历史设计与计划：`docs/superpowers/specs/`、`docs/archive/`
- 最近验收：[Phase 32](./PHASE32-ACCEPTANCE.md)（上一阶段 [Phase 31](./PHASE31-ACCEPTANCE.md) / [Phase 30](./PHASE30-ACCEPTANCE.md)）；历史验收：Phase 20–29
