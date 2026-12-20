# 应用内快捷键说明与悬停提示设计稿（2026-12-20）

- **状态**：已批准并实施
- **日期**：2026-12-20
- **范围**：`D-player.Core`（同源只读清单 + 防漂移单测）+ WPF 主壳纯 XAML 接线（`SettingsDialog.xaml`、`PlayerBar.xaml`、`LibraryView.xaml`）

## 1. 意图与背景

Phase 36 引入了一整套主窗口快捷键与系统媒体操控，但界面上此前只有底部「设置」按钮的 `ToolTip` 标出了 `Ctrl+,`，其余快捷键与列表局部快捷键没有在应用内明示，用户很难发现或查阅。

## 2. 目标、非目标与约束

- **目标**
  - 让用户悬停常用播放控制按钮和音乐库搜索框时即时看到对应键位。
  - 在「设置」弹窗底部提供一份结构清晰、视觉与现有卡片一致的只读「快捷键」总表。
  - 保证快捷键代码枚举（`WindowShortcutAction`）与界面说明清单同源，并通过单元测试防止未来增删快捷键时漏改说明。
- **非目标**
  - 不提供自定义改键、不在主界面新增常驻入口按钮、不改变现有快捷键映射或焦点避让规则。
- **约束**
  - `D-player.Core` 与 `Tests` 保持 `net11.0-windows`（100% WPF-free）。
  - `Views/Dialogs/SettingsDialog.xaml.cs`（540 LOC）、`Views/Controls/PlayerBar.xaml.cs`（590 LOC）与冻结的 `D-player.WinUI/` 均保持 **0 行改动**。
  - 零 `#pragma warning disable` / `NoWarn`，零新增 NuGet 包。

## 3. 备选方案与选型

1. **方案一（已选定）**：设置弹窗新增只读「快捷键」卡片 + 补齐主界面常用按钮/搜索框 `ToolTip`。
   - 优点：主界面保持极简零新增图标，悬停发现 + 设置查表两层互补，零 code-behind 增量。
   - 权衡：不打开设置时无法一次看到完整全表。
2. **方案二**：独立快捷键速查弹窗 + 主界面常驻 `?` / 键盘小按钮 + 补齐 `ToolTip`。
   - 权衡：主界面可见度更高，但增加常驻按钮与新窗体维护成本。
3. **方案三**：方案一 + 隐藏 `F1` 弹出速查窗。
   - 权衡：方便键盘党一键查表，但 `F1` 本身仍是隐藏键位，且多维护一个弹窗。

## 4. 设计细节

### 4.1 Core 同源清单与防漂移单测

在 `D-player.Core/Models/WindowShortcutAction.cs` 新增：

- `ShortcutHintItem(string KeyGesture, string Description, IReadOnlyList<WindowShortcutAction> Actions)`
- `ShortcutHintGroup(string Title, IReadOnlyList<ShortcutHintItem> Items)`
- `WindowShortcutCatalog.Groups`（只读静态集合）：
  - **播放控制**：`Space`（播放 / 暂停）、`← / →`（快退 / 快进 5 秒）、`Ctrl + ← / →`（上一首 / 下一首）、`Ctrl + ↑ / ↓`（音量 +5% / -5%）、`Ctrl + M`（静音 / 取消静音）、`多媒体键`（系统媒体控制）
  - **导航与列表**：`Ctrl + F`（聚焦音乐库搜索框）、`Ctrl + ,`（打开设置）、`Esc`（清空搜索（搜索框内））、`Enter`（打开选中项 / 播放选中曲目）、`Delete`（从当前歌单移除选中曲目）

新增 `Tests/Models/WindowShortcutCatalogTests.cs`，断言除 `None` 外每个 `WindowShortcutAction` 恰好映射一次且无空文案，确保清单与决策器永不漂移。

### 4.2 纯 XAML 设置卡片

`Views/Dialogs/SettingsDialog.xaml` 通过 `xmlns:models="clr-namespace:DPlayer.Models;assembly=D-player.Core"` 直接绑定 `ItemsSource="{x:Static models:WindowShortcutCatalog.Groups}"`：

- 在「音频可视化」卡片下方新增 `快捷键` 标题与同风格深紫卡片（`BackgroundSecondary`、`CornerRadius="8"`），右侧键帽使用 `BackgroundPrimary` 底 + `BackgroundTertiary` 细边框。
- 卡片下方附简短斜体说明：`输入框聚焦时自动避让文字输入；硬件多媒体键与 Windows 系统媒体卡片全局生效`。

### 4.3 主界面 `ToolTip` 补齐

与既有 `设置 (Ctrl+,)` 格式保持一致：

- `Views/Controls/PlayerBar.xaml`：
  - 上一首 → `上一首 (Ctrl+←)`
  - 播放 / 暂停 → `播放 / 暂停 (Space)`
  - 下一首 → `下一首 (Ctrl+→)`
  - 静音按钮 → `静音 / 取消静音 (Ctrl+M)`（`DataTrigger` 在 `VolumeSlider.Visibility == Collapsed` 时关闭 `ToolTipService.IsEnabled`，避免窄窗 `< 685px` 与竖向音量胶囊冲突）
- `Views/Controls/LibraryView.xaml`：
  - 搜索框 → `搜索艺术家、专辑或曲目 (Ctrl+F)`
