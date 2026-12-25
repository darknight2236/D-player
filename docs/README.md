# 文档地图

## 当前文档

- [README](../README.md) — 入口、快速开始、当前限制
- [PROJECT.md](./PROJECT.md) — 架构、模块、数据流、已知陷阱
- [COUPLING.md](./COUPLING.md) — 耦合分析、隐式契约、不要做的事
- [PHASE41-ACCEPTANCE.md](./PHASE41-ACCEPTANCE.md) — 当前最近一次验收（Aero × Fluent 视觉重构与双主题系统 · Core + WPF）
- [PHASE40-ACCEPTANCE.md](./PHASE40-ACCEPTANCE.md) — 上一阶段验收（架构解耦与全链路性能优化 · Core + WPF）
- [PHASE40-PERF-BASELINE.md](./PHASE40-PERF-BASELINE.md) / [PHASE40-PERF-AFTER.md](./PHASE40-PERF-AFTER.md) — Phase 40 改前（`5426906`）与改后（`3480809`）基准读数
- [PHASE39-ACCEPTANCE.md](./PHASE39-ACCEPTANCE.md) — 上一阶段验收（ReplayGain 响度均衡与本地 EBU R128 扫描 · Core + WPF）
- [PHASE38-ACCEPTANCE.md](./PHASE38-ACCEPTANCE.md) — 上一阶段验收（正在播放队列抽屉与临时插队 · Core + WPF）
- [PHASE37-ACCEPTANCE.md](./PHASE37-ACCEPTANCE.md) — 本地歌词显示与右栏折叠封面布局验收（Core + WPF）
- [PHASE36-ACCEPTANCE.md](./PHASE36-ACCEPTANCE.md) — 上一阶段验收（Windows 系统媒体集成、快捷键与深色系统托盘 · Core + WPF）
- [PHASE35-ACCEPTANCE.md](./PHASE35-ACCEPTANCE.md) — 上一阶段验收（ASIO 音频输出模式支持 · Core + WPF）
- [PHASE34-ACCEPTANCE.md](./PHASE34-ACCEPTANCE.md) — 上一阶段验收（同规格音频采样级无缝播放 · Gapless Playback，Core）
- [PHASE33-ACCEPTANCE.md](./PHASE33-ACCEPTANCE.md) — 音乐库多碟专辑统一归并与详情页分碟展示验收（Core + WPF）
- [PHASE32-ACCEPTANCE.md](./PHASE32-ACCEPTANCE.md) — WASAPI Exclusive 独占音频输出模式验收（Core + WPF）
- [PHASE31-ACCEPTANCE.md](./PHASE31-ACCEPTANCE.md) — 音频输出设备切换验收（含 Phase 31.1 窄窗悬浮音量条与 Phase 31.2 工具栏窄窗自适应）
- [PHASE30-ACCEPTANCE.md](./PHASE30-ACCEPTANCE.md) — 音频实时路径性能重写验收
- [PHASE29-ACCEPTANCE.md](./PHASE29-ACCEPTANCE.md) — 非音频路径现代化验收
- [PHASE28-ACCEPTANCE.md](./PHASE28-ACCEPTANCE.md) — 升级到 .NET 11 验收
- [PHASE27-ACCEPTANCE.md](./PHASE27-ACCEPTANCE.md) — 多碟专辑归并验收
- [PHASE26-ACCEPTANCE.md](./PHASE26-ACCEPTANCE.md) — 库 → 歌单验收
- [PHASE25-ACCEPTANCE.md](./PHASE25-ACCEPTANCE.md) — 搜索与实时监听验收

## 历史验收与决策

- [PHASE24-ACCEPTANCE.md](./PHASE24-ACCEPTANCE.md) — 音乐库视图验收
- [PHASE23-ACCEPTANCE.md](./PHASE23-ACCEPTANCE.md) — WinUI 频谱/EQ（已验收）
- [PHASE22-ACCEPTANCE.md](./PHASE22-ACCEPTANCE.md) — WinUI 功能补齐
- [PHASE21-ACCEPTANCE.md](./PHASE21-ACCEPTANCE.md) — WinUI 视觉打磨
- [PHASE20-COMPARISON.md](./PHASE20-COMPARISON.md) — 两壳对比与续投决策

这些文档保留当时读数，不回填当前状态；当前能力以 README/PROJECT 为准。

## 设计稿

- `superpowers/specs/` — Phase 14–40 的 D-player 设计稿；Phase 24/25 是音乐库实现的直接依据，Phase 26 是库→歌单的直接依据，[Phase 28 设计](./superpowers/specs/2026-11-12-d-player-phase28-net11-upgrade-design.md) 是 net11 升级的直接依据，[Phase 29 设计](./superpowers/specs/2026-11-12-d-player-phase29-modernization-design.md) 是非音频现代化的直接依据，[Phase 30 设计](./superpowers/specs/2026-11-13-d-player-phase30-audio-realtime-design.md) 是音频实时路径重写的直接依据，[Phase 31 设计](./superpowers/specs/2026-12-14-d-player-phase31-audio-device-switching-design.md)、[Phase 31.1 补充设计](./superpowers/specs/2026-12-16-d-player-narrow-volume-popup-design.md) 与 [Phase 31.2 补充设计](./superpowers/specs/2026-12-17-d-player-playlist-toolbar-responsive-design.md) 是音频输出设备切换、窄窗悬浮音量条与曲目列表工具栏自适应的直接依据，[Phase 32 设计](./superpowers/specs/2026-12-17-d-player-phase32-wasapi-exclusive-design.md) 是 WASAPI Exclusive 独占音频输出模式的直接依据，[Phase 33 设计](./superpowers/specs/2026-12-18-d-player-phase33-multidisc-album-grouping-design.md) 是音乐库多碟专辑统一归并与详情页分碟展示的直接依据，[Phase 34 设计](./superpowers/specs/2026-12-18-d-player-phase34-gapless-playback-design.md) 是同规格音频采样级无缝播放（Gapless Playback）的直接依据，[Phase 35 设计](./superpowers/specs/2026-12-19-d-player-phase35-asio-output-design.md) 是 ASIO 音频输出模式支持的直接依据，[Phase 36 设计](./superpowers/specs/2026-12-20-d-player-phase36-smtc-shortcuts-tray-design.md) 是 Windows 系统媒体集成、快捷键与深色系统托盘的直接依据，[Phase 37 设计](./superpowers/specs/2026-12-20-d-player-phase37-lyrics-display-design.md) 是本地歌词显示与右栏折叠封面布局的直接依据，[Phase 38 设计](./superpowers/specs/2026-12-22-d-player-phase38-play-queue-design.md) 是正在播放队列抽屉与临时插队的直接依据，[Phase 39 设计](./superpowers/specs/2026-12-24-d-player-phase39-replaygain-design.md) 是 ReplayGain 响度均衡与本地 EBU R128 扫描的直接依据，[Phase 40 设计](./superpowers/specs/2026-12-25-d-player-phase40-architecture-and-performance-design.md) 是架构解耦与全链路性能优化的直接依据。
- `superpowers/plans/` — 十四份刻意未跟踪的 Phase 24–36 本地实现计划，不属于发布面。
- `archive/specs/` — UmaPlayer 时代（Phase 1–13）设计稿。
- `archive/plans/` — Phase 1–23 实现计划。

## 维护规则

- 现状文档（README/PROJECT/COUPLING）在行为变化时更新；验收文档是历史证据，不回改。
- 不再把提交清单、逐阶段计数历史复制进现状文档；查历史用 `git log`。
- 新增阶段性设计/计划时，完成后移入 `archive/` 或删除（git 历史仍保留）。
