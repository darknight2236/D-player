# D-player 底部输出菜单保持展开与原地刷新简版设计（2026-12-19）

## 1. 意图与背景（Intent & Why）

底部播放栏 `PlayerBar` 的输出切换菜单目前使用 WPF 默认 `MenuItem`（`StaysOpenOnClick = false`），点击任意菜单项（输出模式或设备/ASIO 驱动）后菜单都会立即自动收起。当用户想跨模式切换输出设备（例如从 `ASIO` 切到 `WASAPI` 并同时换选设备，或从 `WASAPI` 切到 `ASIO` 并选定驱动）时，不得不连续点开两次菜单，连续对比切换也不够顺手。

## 2. 目标、非目标与反目标（Goals / Non-Goals / Anti-Goals）

- **目标**：
  - 点击顶部三态输出模式（`WASAPI 共享模式` / `WASAPI 独占模式` / `ASIO 模式`）或下方具体设备/ASIO 驱动后，菜单均保持展开；
  - 点击瞬间原地刷新顶部模式勾选 `✓` 与分割线下方的目标模式设备/驱动列表，并实时触发切换；
  - 仅在点击菜单外空白处、按 `Esc`、窗口失焦、再次点击底部输出按钮或弹出模态错误对话框时收起菜单。
- **非目标**：
  - 不改动 `SettingsDialog`；
  - 不改动 `D-player.WinUI`（保持 0 文件改动，过门禁 3）；
  - 不新增 DI 服务、ViewModel 或修改 `IPlaybackService` 契约。
- **反目标**：
  - 禁止在具体设备/驱动项的 `MouseLeftButtonUp` 事件同步栈内移除被点击的 `MenuItem` 自身，防止 WPF `MenuBase` 丢失鼠标捕获导致菜单意外闪退；
  - 禁止在弹出错误对话框时让悬浮菜单遮挡模态弹窗。

## 3. 工程约束（Constraints）

- `Views/Controls/PlayerBar.xaml.cs`（当前 502 LOC）修改后严格保持 `< 600 LOC`；
- `D-player.Core` 保持 100% WPF-free，`IPlaybackService` 保持 25 成员零变化；
- 直接复用 `PlayerViewModel.Output.cs` 在首个 `await` 之前同步更新 `OutputMode` / `SelectedDeviceId` / `SelectedAsioDriver` 的特性以及既有 `_deviceSelectVersion` 代际守卫，在展开菜单内快速连点“模式 → 设备”天然防竞态。

## 4. 备选方案与取舍（Approaches）

| 方案 | 交互方式 | 取舍 | 结论 |
|---|---|---|---|
| 方案一 | 仅模式项保持展开并刷新列表，点设备项自动收起 | 选完设备少一次关菜单点击，但不便于在同一次展开内连续对比试听多个设备 | 未采用 |
| **方案二** | **模式项与设备/驱动项点击后均保持展开、原地即时刷新列表与勾选态，点空白处 / `Esc` / 再点输出按钮收起** | 选完需点空白处或按 `Esc` 收起，但最符合“切模式后下方列表直接刷新可供继续选择、连续切换不被打断”的预期 | **已采用** |
| 方案三 | 二级级联子菜单（悬停模式展开设备子菜单） | 按钮靠近窗口右下角，窄窗（`600px`）与屏幕边缘易左右翻转，斜移鼠标易误收起 | 弃用 |

## 5. 已决交互与实现交接边界（Decided How & Builder Scope）

- **用户已确认**：采用方案二，菜单内点击模式与设备/驱动均保持展开，切模式后分割线下方列表直接原地刷新为目标模式的可用设备/驱动并实时生效。
- **实现层细节（留给实现阶段）**：
  1. `Views/Controls/PlayerBar.xaml` 中 `OutputDeviceMenuItemStyle` 统一设置 `<Setter Property="StaysOpenOnClick" Value="True"/>`；
  2. `Views/Controls/PlayerBar.xaml.cs` 固定保留顶部 3 个模式 `MenuItem`（索引 `0..2`）与首条 `Separator`（索引 `3`）；点击模式项发起 `SelectOutputModeAsync` 后同步刷新三项 `IsChecked` 并仅替换索引 `4` 起的下方列表（被点击的模式项自身留在视觉树中，保持 `MenuBase` 鼠标捕获稳定）；
  3. 点击下方设备/驱动项发起 `SelectOutputDeviceAsync` / `SelectAsioDriverAsync` 后同步原地更新下方设备项的 `IsChecked`；若原先存在离线保留项（`（未连接）` / `（未安装）`）且现已改选在线项，经 `Dispatcher.BeginInvoke` 在输入栈退出后安全移除失效离线项；
  4. 维护当前活动菜单引用使再次点击 `OutputDeviceButton` 时可主动收起菜单，并在异常处理弹出 `ConfirmDialog.ShowError` 前显式置 `menu.IsOpen = false`。
