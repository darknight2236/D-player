# Phase 31.1 补充设计：窄窗底部播放栏悬浮音量条（WPF + Core）

- 日期：2026-12-16
- 状态：已交付并验收（core + 实机 GUI，2026-12-16 · [验收记录](../../PHASE31-ACCEPTANCE.md#8-phase-311-补充验收窄窗悬浮音量条2026-12-16)）
- 代码基线：`master` / `0abec8f`（Phase 31 已合入；`D-player.WinUI` 壳继续冻结）
- 规格尺度：小范围交互增强（Small Change）
- 关联：[Phase 31 设计](2026-12-14-d-player-phase31-audio-device-switching-design.md) · [Phase 31 验收](../../PHASE31-ACCEPTANCE.md)

---

## 1. 背景与意图（Intent & Why）

在 Phase 31 中，[PlayerBar.xaml.cs](../../../Views/Controls/PlayerBar.xaml.cs) 会在播放栏宽度低于 `685px` 时将内嵌横向 `VolumeSlider` 设为 `Visibility.Collapsed`，保证右侧按钮组不与居中传输按钮重叠。但此时右侧仅剩绑定了 `ToggleMuteCommand` 的 `32×32` 喇叭按钮，用户在窄窗下只能静音/取消静音，无法在不拉宽窗口或打开「设置」弹窗的前提下直接调节音量大小。

本补充增强旨在补齐窄窗下的无缝调音体验，同时保持宽窄窗口完全一致的操作习惯。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）

- **窄窗悬浮音量条**：当 `PlayerBar.ActualWidth < 685px`（内嵌 `VolumeSlider` 收起）时，鼠标悬停在喇叭按钮上方即向上浮出深色竖向音量胶囊（顶部百分比 + 竖向 `Slider`），支持单击轨道跳转、拖动拇指及滚轮微调。
- **左键语义零割裂**：宽窗与窄窗下左键单击喇叭按钮仍统一执行 `ToggleMuteCommand`（静音/取消静音）。

### 2.2 非目标（Non-Goals）

- **宽/中窗保持原样**：`ActualWidth >= 685px` 时内嵌横向 `VolumeSlider` 已经可见，悬停喇叭按钮**不再重复弹出**悬浮胶囊（滚轮仍可在喇叭按钮上步进调音）。
- **WinUI 3 壳继续冻结**：`D-player.WinUI` 不新增 UI，只保留门禁 3 零警告编译。
- **持久化字段零新增**：复用既有 `AppSettings.DefaultVolume` 与 `PlayerViewModel.Volume` 实时写盘逻辑。

### 2.3 反目标（Anti-Goals）

- **绝不改变左键点击肌肉记忆**：不得因窗口变窄把单击喇叭从“静音”改成“弹出”。
- **绝不允许成为顶层幽灵窗口**：当主窗失去焦点（`Deactivated`）、拖动（`LocationChanged`）、状态变化/最小化（`StateChanged`）、拉宽回 `>= 685px`、按下 `Esc` 或点击同排输出设备/均衡器/设置按钮时，悬浮 `Popup` 必须立即强制收起。
- **绝不允许拖拽途中意外消失**：用户按住悬浮滑块拖动时即便鼠标短暂移出胶囊边界，也不得中断拖拽或收起 `Popup`。

---

## 3. 工程约束

- `D-player.Core` 保持 100% WPF-free（严禁引用 `System.Windows.*`）。
- `PlayerViewModel.cs` 总行数保持 `< 600 LOC`（当前 573 行）。
- 全仓零 `#pragma warning disable` / `NoWarn`，并保持 `tools/verify-gates.ps1 -Full` 与 `Invoke-CouplingAudit.ps1` 全绿。

---

## 4. 候选方案与取舍（Approaches）

| 方案 | 交互方式 | 取舍与结论 |
|---|---|---|
| **方案 A（选定）** | 窄窗悬停喇叭按钮自动向上浮出竖向音量胶囊 + 滚轮微调；左键单击保持秒切换静音 | **采纳**：符合桌面播放器直觉，宽窄窗下左键静音肌肉记忆 100% 统一；代价是需妥善处理 `~180ms` 移出桥接防抖与窗口失焦/拖拽自动收起 |
| 方案 B（弃用） | 窄窗左键单击改为弹出/关闭悬浮音量条，静音键移进浮层内部 | 弃用：同一按钮在 684px 与 686px 下的左键行为突变，快速静音多一步操作 |
| 方案 C（弃用） | 左键保持静音，右键点击喇叭弹出悬浮音量条 | 弃用：右键入口较隐蔽，窄窗状态下可发现性不足 |

---

## 5. 已确认的交互决策（User-Decided）

- 采用 **方案 A**：窄窗（`< 685px`）悬停喇叭按钮自动浮出悬浮音量条，支持滚轮调节，左键点击喇叭保持静音开关。

---

## 6. 默认工程细节（Builder Calls）

以下细节在我方实现前默认按以下约定落地，如有调整意向请直接告知：

1. **悬浮胶囊视觉与定位**
   - 使用带透明圆角的 `Popup`（`AllowsTransparency="True"`、`StaysOpen="True"`、`Placement="Top"` 对齐 `MuteButton` 水平中轴、`VerticalOffset="-6"`）。
   - 内层深色圆角卡片（`BackgroundSecondary` 底色、`BackgroundTertiary` `1px` 描边、`CornerRadius="8"`、宽约 `44px`），顶部居中展示只读整数百分比 `VolumePercentText`（如 `"50%"`，无空格），下方放置 `100px` 高的竖向 `Slider`（底部 `0`、顶部 `1`）。
2. **竖向 `Slider` 主题适配**
   - 在 [Themes/Controls.xaml](../../../Themes/Controls.xaml) 隐式 `Style TargetType="Slider"` 中新增 `Orientation="Vertical"` 触发器（`Width="20"`、`Height="Auto"`、`4px` 宽圆角竖向轨道、底部紫色已填充段 + 顶部深灰未填充段 + `14px` 圆形 `Thumb`），保留 `PART_Track` 与 `IsMoveToPointEnabled="True"`，避免覆盖全局横向 `SeekBar` 与 `SettingsDialog` 滑块样式。
3. **悬停桥接防抖与强制收起边界**
   - 窄窗态下 `MuteButton` 触发 `MouseEnter` 时立即展开；离开 `MuteButton` 与胶囊根容器后启动 `180ms` 延时关闭计时器，光标跨越间隙移入胶囊或正处于 `Thumb.DragStarted` / 滑块鼠标捕获态时取消计时并保持展开（拖拽或捕获释放后若光标已不在触发区与胶囊内再收起）。
   - 当 `PlayerBar` 宽度升至 `>= 685px`、按下 `Esc`、点击 `OutputDeviceButton` / `EqualizerButton` / `SettingsButton`、宿主 `Window` 触发 `Deactivated` / `LocationChanged` / `StateChanged` 或控件 `Unloaded` 时立即置 `IsOpen = false` 并退订窗口事件避免内存泄漏。
4. **滚轮微调与 ViewModel 支撑**
   - 在 [PlayerViewModel.cs](../../../D-player.Core/ViewModels/PlayerViewModel.cs) 新增只读计算属性 `VolumePercentText`（随 `Volume` 变更通知）与公开方法 `AdjustVolumeByStep(float delta)`，默认鼠标滚轮每格步进 `±0.05f`（即 `±5%`），钳制在 `[0f, 1f]`；处于静音状态且向上滚动调大时复用 `OnVolumeChanged` 自动解除静音并写盘。
   - `MuteButton`（宽窄窗均可用）与悬浮音量胶囊均响应 `MouseWheel` 并标记 `e.Handled = true`。

---

## 7. 待留给实现计划的验证口径

- 新增 `PlayerViewModelTests` 单元测试覆盖 `VolumePercentText` 格式化、多档边界钳制与静音状态下步进解静音写盘行为。
- 实机 GUI 验收验证 `>= 685px` 悬停不弹出、`600×500` 窄窗悬停弹出、百分比更新、轨道点按/拖拽/滚轮调音、移出延时收起以及失焦/拖窗/拉宽/Esc/互切弹出菜单立即关闭（并同步更新验收文档或补充记录）。
