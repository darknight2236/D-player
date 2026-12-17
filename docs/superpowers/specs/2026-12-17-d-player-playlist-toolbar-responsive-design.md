# Phase 31.2 补充设计：曲目列表顶部工具栏窄窗自适应（WPF）

- 日期：2026-12-17
- 状态：已交付并验收（WPF 实机 GUI，2026-12-17 · [验收记录](../../PHASE31-ACCEPTANCE.md#9-phase-312-补充验收曲目列表顶部工具栏窄窗自适应2026-12-17)）
- 代码基线：`master` / `a639705`（Phase 31 与 Phase 31.1 已合入；`D-player.WinUI` 壳继续冻结）
- 规格尺度：小范围交互修复与增强（Small Change）
- 关联：[Phase 31 设计](2026-12-14-d-player-phase31-audio-device-switching-design.md) · [Phase 31.1 设计](2026-12-16-d-player-narrow-volume-popup-design.md) · [Phase 31 验收](../../PHASE31-ACCEPTANCE.md)

---

## 1. 背景与意图（Intent & Why）

当前 [PlaylistView.xaml](../../../Views/Controls/PlaylistView.xaml) 顶部工具栏（`Grid.Row="0"`）在单列 `Grid` 中同时放置了左侧横向 `StackPanel`（`添加`、`导入文件夹`、`导入列表`、`导出列表`、`清空` 五枚带文字按钮，完整展开约需 `440~456px`）与右侧仅在文件夹绑定歌单下显示的 `刷新文件夹` 按钮。

由于主窗口默认左右侧栏及两条 `GridSplitter` 合计占用 `388px`，叠加 `PlaylistView` 外层左右边距 `32px`，在默认启动窗宽 `800px`、最小窗宽 `600×500` 或用户手动向内拖拽 `GridSplitter` 时，`StackPanel` 既不会随可用宽度收起文字标签，也不会避让右侧 `刷新文件夹` 按钮，导致右侧若干按钮被直接裁切消失或与刷新按钮重叠。

本补充改进旨在让曲目列表顶部工具栏与底部 `PlayerBar` 一样具备平滑的宽度自适应能力，保证任意合法窗口尺寸与分栏比例下 5 枚操作按钮及 `刷新文件夹` 按钮均完整可见、一键直达、零裁切、零重叠。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）

- **双态渐进自适应**：当工具栏左侧可用宽度足以单行容纳完整文字按钮时，展示现有的「图标 + 文字」完整按钮；当可用宽度不足时，5 枚按钮整组切换为与左侧栏一致的 `28×28` 纯图标紧凑按钮（`14×14` 矢量图标 + 完整中文 `ToolTip`）。
- **左右分列防撞 + 极限窄栏折行兜底**：左侧操作组与右侧 `刷新文件夹` 按钮严格分列排布、互不覆盖；在 `800×650` 默认窗宽与 `600×500` 最小窗宽（默认分栏常规歌单）下，5 枚紧凑图标按钮单行完整呈现、不额外挤压下方曲目列表高度；当显示 `刷新文件夹` 按钮或用户把 `GridSplitter` 拖至极限窄栏（`< 156px`）时，左侧容器通过 `WrapPanel` 自动折行兜底，绝不发生裁切丢失。

### 2.2 非目标（Non-Goals）

- **业务与核心层零变更**：不改动任何按钮原有的命令绑定、确认弹窗与导入/导出逻辑，`D-player.Core` 不新增持久化字段或业务代码。
- **不引入二级溢出菜单**：所有 5 枚工具栏按钮在宽窄态下均保持一级直达，不折叠进 `⋯` 弹出菜单。
- **WinUI 3 壳继续冻结**：`D-player.WinUI` 不做功能变更，仅保持门禁 3 零警告编译通过。

### 2.3 反目标（Anti-Goals）

- **绝不按 `MainWindow.ActualWidth` 硬编码整窗断点**：用户可随时拖动左右 `GridSplitter` 改变中栏宽度，响应式切换必须完全取决于工具栏左侧操作容器自身的实时 `ActualWidth`。
- **绝不允许临界点布局抖动（展开/收起死循环）**：按钮切换为纯图标后自身 `DesiredSize` 会变小，严禁用收缩后的实时 `DesiredSize` 反向判定回切完整态，必须对比恒定的完整态所需宽度阈值。
- **绝不破坏深色主题与危险操作提示**：任何显式或内联按钮 `Style` 必须保留 `BasedOn="{StaticResource {x:Type Button}}"`，且 `清空` 按钮在完整态与纯图标态下悬停均保持 `DangerHover` 红色高亮（连同垃圾桶矢量描边一并变红）。

---

## 3. 工程约束

- `D-player.Core` 保持 100% WPF-free（严禁引用 `System.Windows.*`）。
- [PlaylistView.xaml.cs](../../../Views/Controls/PlaylistView.xaml.cs) 总行数保持 `< 600 LOC`（当前 `456` 行）。
- 全仓零 `#pragma warning disable` / `NoWarn`，并保持 `tools/verify-gates.ps1 -Full -Audio` 与 `Invoke-CouplingAudit.ps1` 全绿。

---

## 4. 候选方案与取舍（Approaches）

| 方案 | 交互与布局方式 | 取舍与结论 |
|---|---|---|
| **方案 A（选定）** | 双列工具栏 + 宽度不足时 5 枚按钮整组切换为 `28×28` 纯图标紧凑模式（补齐中文 `ToolTip`），外层 `WrapPanel` 作极限窄栏折行兜底 | **采纳**：与底部 `PlayerBar` 及左侧栏 `PlaylistsSidebarView` 紧凑图标风格一致；`600×500` 默认分栏下 `156px` 单行全露不占纵向列表高度，极限压窄时又能自动折行保底，所有操作始终一键直达 |
| 方案 B（弃用） | 保留排得下的文字按钮，右侧溢出项收入 `⋯` 深色弹出菜单 | 弃用：窄窗下 `导出列表`、`清空` 等高频操作退化为两步点击，且弹出菜单状态管理更重 |
| 方案 C（弃用） | 保持完整「图标 + 文字」尺寸不变，仅将 `StackPanel` 换为 `WrapPanel` 自动换行 | 弃用：`600×500` 最小窗口下会折成 2~3 行，额外吞掉曲目列表约 `60~70px` 的纵向可视空间 |

---

## 5. 已确认的交互决策（User-Decided）

- 采用 **方案 A**：渐进紧凑纯图标模式 + `WrapPanel` 极限窄栏折行兜底。

---

## 6. 默认工程细节（Builder Calls）

以下细节在实现前默认按以下约定落地，如有调整意向请直接告知：

1. **双列工具栏防撞结构**
   - 将 [PlaylistView.xaml](../../../Views/Controls/PlaylistView.xaml) 的 `Grid.Row="0"` 改为双列 `Grid`：`Column 0`（`Width="*"`）承载 `WrapPanel x:Name="ToolbarActionsPanel" Orientation="Horizontal"`；`Column 1`（`Width="Auto"`）承载右侧 `28×28` 的 `RefreshFolderButton`（可见时带 `Margin="6,0,0,0"`、`VerticalAlignment="Top"`）。
   - 当 `HasSourceFolder == false` 时 `Column 1` 自动坍缩为 `0px`，`Column 0` 独占整行宽度；当 `HasSourceFolder == true` 时自动让出右侧刷新按钮空间，彻底消除左右覆盖。
2. **恒定展开阈值与无抖动双态切换**
   - 5 枚按钮统一固定 `Height="28"`（消除完整态与纯图标态切换时的行高跳动）。
   - 控件首次 `Loaded`（处于初始完整态）时对 5 枚按钮执行一次无限宽 `Measure`，缓存当前系统字体度量下的完整单行所需宽度 `_expandedActionsRequiredWidth`，并与安全下限 `456px` 取 `Math.Max` 作为恒定展开阈值。
   - 在 `ToolbarActionsPanel.SizeChanged`、`Loaded`、`DataContextChanged` 及 `HasSourceFolder` 属性变更时统一评估 `ToolbarActionsPanel.ActualWidth`：
     - **完整态（`>= 阈值`）**：按钮 `Width = Auto`、`Padding="12,0"`、图标 `12×12`、文字 `Visible`（`Margin="4,0,0,0"`），按钮间使用右外边距 `Margin="0,0,8,0"`（末枚为 `0`）。
     - **紧凑纯图标态（`< 阈值`）**：按钮 `Width="28"`、`Height="28"`、`Padding="0"`、图标切换为 `14×14`（对齐 `PlaylistsSidebarView`）、文字 `Collapsed`。当 `ActualWidth >= 156px`（`5×28 + 4×4`，覆盖 `600×500` 默认分栏下约 `164px` 的可用宽度）时使用单行右外边距 `Margin="0,0,4,0"`（末枚为 `0`）；当极端压窄至 `< 156px` 触发 `WrapPanel` 折行时切换为带 `4px` 行距的 `Margin="0,0,4,4"`，且使用右外边距而非左外边距保证折入第二行的首枚按钮严格左对齐 `X = 0`。
3. **中文 `ToolTip`、无障碍名称与 `清空` 红色悬停警示**
   - 为全部 5 枚按钮统一配置中文 `ToolTip` 与 `AutomationProperties.Name`：
     1. `添加`：`添加音频文件`
     2. `导入文件夹`：`导入文件夹`
     3. `导入列表`：`导入 M3U / M3U8 / PLS，追加到当前歌单`
     4. `导出列表`：`把当前歌单导出为 .m3u8`
     5. `清空`：`清空当前歌单`
   - `清空` 按钮保留 `BasedOn="{StaticResource {x:Type Button}}"` 与 `IsMouseOver=True -> Foreground="{StaticResource DangerHover}"`，垃圾桶 `Path.Stroke` 保持绑定祖先 `Button.Foreground`，确保纯图标态悬停时图标同样变红警示。

---

## 7. 待留给实现计划的验证口径

- 执行 `tools/verify-gates.ps1 -Full -Audio` 与 `tools/coupling-audit/Invoke-CouplingAudit.ps1`，确保编译零警告、单元测试与耦合审计全绿。
- 实机 GUI 验收（配合 `%LOCALAPPDATA%\D-player\*.json` SHA-256 备份与字节级还原校验）验证宽窗 `1000×650` 完整文字态、默认窗宽 `800×650` 与最小窗宽 `600×500` 单行紧凑纯图标态、`ToolTip` 与 `清空` 红色悬停态，以及文件夹绑定歌单与拖拽 `GridSplitter` 极限窄栏下的自动折行无重叠表现，并同步更新验收与项目现状文档。
