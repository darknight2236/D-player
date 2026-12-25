# D-player 阶段 41 设计文档：Aero × Fluent 视觉重构与双色主题体系

> 文档日期：2026-12-25 · 目标基线：`master`（Phase 40 收官后 `c97cb47`）· 适用范围：`D-player`（WPF 主壳）+ 极小配置模型扩展（`D-player.Core`）

---

## 1. 背景与设计意图（Why）

阶段 40 已完成 Core 与 WPF 大类拆解、虚拟化与全链路性能优化，界面结构已具备低耦合重构条件。基于实机多页面（专辑详情、歌单列表、专辑网格、艺术家列表、播放队列抽屉、右侧信息栏与底栏）截图诊断，当前 WPF 视觉层存在四类核心痛点：

1. **整体层次生硬、拼贴感重（用户最强烈共鸣点）**：
   - `PlayerBar` 内层 `Grid` 带 `Margin="16,8"` 与实色背景，导致底栏四周露出一圈直角黑缝；
   - 左侧栏、主内容卡、右侧面板与标题栏仅靠两三个扁平深灰矩形硬切，缺少通透材质与细腻描边层级；
   - 选中态统一使用高饱和实心纯紫 `#5C2DCF`（`AccentPressed`）整块刷满，在低饱和灰紫底色上突兀偏重。
2. **主题资产碎片化、缺少双色体系**：
   - `Themes/Colors.xaml` 仅含 11 个基础画刷，`Themes/Fonts.xaml` 仅含 3 档字号；各视图（`PlaylistView`、`LibraryView`、`LibraryAlbumDetailView`、`LibrarySearchView`、`PlayQueueDrawer`、`TrackInfoView`）内联了大量重复行样式、按钮模板及硬编码十六进制色值。
3. **封面裁切与页面排布粗糙**：
   - WPF `Border.CornerRadius` 不会自动裁剪子 `<Image>`，导致所有专辑网格、专辑详情与右侧信息栏封面均为锋利 90° 直角；
   - 专辑详情头部信息与「播放全部」按钮割裂，封面右侧大片留白；
   - 搜索框缺少放大镜图标，且空查询时右侧独立「清空」按钮常驻占位。
4. **列表扫视噪音与右侧面板拥挤**：
   - 歌单页「标题 / 艺术家 / 专辑」三列居中对齐，且每行末尾常驻 `×` 按钮紧贴时长数字；每行底部的实线分隔过重；
   - 右侧 `TrackInfoView` 的采样率与响度均衡文字堆成两行小灰字，收起封面 `^` 按钮孤立浮在采样率行右侧；歌词视口上下边缘硬切无渐隐；底栏圆形播放键内三角形视觉重心略偏左；中日混排仅依赖 `Segoe UI` 回落，字重层次偏薄。

**核心视觉愿景**：打造一套**以现代 Aero 玻璃质感为主导、融合现代 Fluent Design 秩序与克制感**的桌面音乐播放器外观，并提供同源双色主题——**深色「暮紫琉璃（Twilight Violet Dark）」**与**浅色「霜紫晴璃（Frost Lavender Light）」**，兼顾通透立体感、长时阅读耐看度与低配机零性能回归。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）
- **双色同源主题体系 + 三选一设置**：提供深色「暮紫琉璃」与浅色「霜紫晴璃」，在设置中支持 **`深色` / `浅色` / `跟随系统`** 三选一，切换时全应用（主窗口、所有弹窗、播放队列抽屉、频谱、托盘右键菜单与右键弹出菜单）实时无闪烁生效，并支持跟随 Windows 系统深/浅色自动切换。
- **Win11 原生亚克力（Acrylic）透窗 + 优雅降级**：在 Windows 11 上启用原生 DWM **亚克力毛玻璃**、原生圆角与主题边框色；斜向玻璃折射反光严格控制在**克制低亮度微光档位**（不刺眼、不抢内容）；Win10 / 系统关闭透明 / 远程桌面 / 用户关闭亚克力开关时无缝回落至分层暮紫/霜紫矢量渐变底色。
- **统一设计令牌与样式收口**：建立 `Themes/Tokens.xaml` + `Themes/Palettes/DarkTwilight.xaml` / `LightFrost.xaml` + 重构 `Fonts.xaml` / `Controls.xaml` / `Icons.xaml`，彻底消除各视图重复内联样式与硬编码颜色，兼容既有资源键别名。
- **封面微光氛围**：在右侧 `TrackInfoView` 头部与 `LibraryAlbumDetailView` Hero 头部叠加基于当前封面缩略图轻量采样的柔和顶部氛围光晕。
- **全界面排版与交互精修**：修复实机发现的全部视觉/布局痛点（底栏无缝通栏与胶囊播控坞、宝石球播放键与视觉居中三角、真正圆角裁切封面、歌单左对齐 + 悬停显露 `×`、专辑网格悬停快捷播放钮、一体化专辑 Hero 头部、内置图标搜索框与条件清空、右侧微胶囊徽标、歌词上下边缘渐隐、频谱深/浅适配与静止清零、全部 5 个弹窗视觉统一）。

### 2.2 非目标（Non-Goals）
- **不做 Mica / Mica Alt 材质选项**：按用户决策，窗体透窗材质仅保留 **Acrylic（亚克力）** 一种（配开启/关闭开关）。
- **不做自定义取色器或多配色主题商店**（如 A2 冰蓝 / A3 独立主题等）：只精做「暮紫琉璃（深）」与「霜紫晴璃（浅）」一对同源双色。
- **不做逐像素指针追踪 Fluent Reveal 着色器引擎**：避免列表快速滚动或高频悬停造成 UI 线程重绘开销，改用轻量原生 WPF 状态过渡（边框提亮 + 柔化表面反馈）。
- **不修改音频引擎、无缝播放、音乐库扫描、ReplayGain 算法与业务交互逻辑**。
- **不修改 `D-player.WinUI/`**（严格 0 diff）。

### 2.3 反目标（Anti-Goals）
- **绝不引入离屏文字模糊或彩边发脏**：禁止在含文字容器上使用 `DropShadowEffect` 与 `Window.AllowsTransparency="True"`；全窗柔和半透亚克力模式下，移除半透明文本容器上的强制 `RenderOptions.ClearTypeHint="Enabled"`，采用 Win11 原生亚克力应用同款的 WPF 标准灰度抗锯齿（杜绝子像素彩边），纯色回落模式下保持完整 ClearType；仅允许 `LyricsScrollViewer` 使用轻量垂直 `OpacityMask` 实现歌词边缘真透明渐隐。
- **绝不出现刺眼/过时的 2007 复古厚重高光条**：斜向玻璃折射必须保持极克制微光（深色约 3%–4% 透明白光带，浅色约 18%–24% 柔白光带），不干扰读词与扫表。
- **绝不破坏低配机性能与阶段 40 优化成果**：零常驻动画计时器、频谱空闲严格 0 渲染回调、`VirtualizingTilePanel` 与 `Recycling` 虚拟化完好、封面采样零 LOH 分配。
- **绝不破坏既有数据与架构门禁**：`settings.json` 100% 向后兼容；零新增 NuGet 包；`D-player.Core` 保持 100% WPF-free & WinRT-free；`M2 = 0`、`M3 = 0`、`M4` 成员数不变、`M5`（Core + WPF `> 600 LOC`）保持 0；Debug/Release 0 warning / 0 error；`PlayerBar` 600px 窄窗严格零碰撞；既有快捷键、`AutomationProperties.Name` 与 UIA 契约保持兼容。

---

## 3. 备选方案与选型决策（Approaches）

在头脑风暴阶段，结合本机 Windows 11 环境与阶段 40 架构基线，评估了三种实现路径：

| 方案 | 核心做法 | 主要取舍 | 结论 |
|---|---|---|---|
| **方案一：纯 WPF 矢量玻璃重构** | 保持 `GlassFrameThickness="0"` 纯 WPF 渐变模拟玻璃，仅启用 Win11 圆角；重构令牌与全界面布局 | 风险最低、不碰 DWM 透窗与 `AppSettings`；但缺乏真正透出桌面光影的 Aero“活玻璃”质感，且无封面微光联动 | 放弃 |
| **方案二：Win11 原生亚克力透窗 + 双色主题 + 全界面重构（已选定）** | 在方案一的统一令牌与全界面精修之上，引入 Win11 原生 DWM **Acrylic** 透窗（含 Win10/关闭开关自动回落）、`深色 / 浅色 / 跟随系统` 双色同源色板引擎、轻量封面氛围光与克制过渡动效 | 需精细适配 `WindowChrome` 透窗与最大化工作区边距，并向 `AppSettings` 增加 2 个向后兼容字段；换来纯正 Aero 玻璃灵魂与现代 Fluent 完成度，且保持 0 新 NuGet 与零后台开销 | **选定**（用户明确要求：双色 + 三选一主题设置 + 仅保留亚克力材质） |
| **方案三：方案二 + 全局指针跟随 Reveal 引擎 + 多主题热切系统** | 增加全局鼠标追踪径向高光边框与 A1/A2/A3 多主题包 | 高频鼠标重绘拖累低配机，且多配色超出用户已锁定的 A1 单一品牌色偏好，属于过度设计 | 放弃 |

---

## 4. 视觉设计规范（暮紫琉璃 × 霜紫晴璃）

### 4.1 设计语言分工
- **Aero 视觉主导基因**：
  - 烟熏/霜白半透玻璃窗体层叠 + Win11 原生 Acrylic 透窗；
  - **克制低亮度斜向玻璃折射层**（`AeroSheenOverlay`，单层轻量 `LinearGradientBrush`，`IsHitTestVisible="False"`，不盖住文字清晰度）；
  - 底栏中央**半透玻璃胶囊播控坞** + **触感紫罗兰玻璃宝石球播放键**（上半球柔和顶高光 + 悬停淡光晕）；
  - 流体发光进度槽（内嵌轨道 + 柔光紫渐变填充 + 晶莹圆点 Thumb）；
  - 琉璃质感选中胶囊与封面顶部柔和氛围光晕。
- **Fluent Design 现代骨架**：
  - **顶光浮起描边（Elevation Border）**：表面卡片与按钮使用垂直渐变 `BorderBrush`，上缘 1px 略亮于侧底，在深/浅底色下自然立出轻盈空间层次；
  - **左侧 3px 竖向胶囊指示条**（Active Nav Pill）：标识左侧导航与选中歌单的活跃态，取代老旧整块高饱和纯紫底；
  - **现代圆角与间距体系**：窗口原生圆角（Win11 `DWMWCP_ROUND`）、表面卡 `10px`、大封面 `8px`（右侧展开封面 `10px`）、列表行/输入框/按钮 `6px`、徽标与胶囊 `999px`（或高度一半）；
  - **清晰排版与信息克制**：中日友好字体族栈、列表左对齐、悬停才现的辅助操作、胶囊化状态标签。

### 4.2 双色色板核心色值（设计基准，builder 可按实机对比度微调 ±5% 保持 WCAG AA 可读性）

| 语义角色 | 深色 · 暮紫琉璃 (`DarkTwilight.xaml`) | 浅色 · 霜紫晴璃 (`LightFrost.xaml`) |
|---|---|---|
| **窗体 Acrylic 叠层底色** (`ShellGlassOverlayBrush`) | `#CF111320`（约 81% 不透明深烟熏紫黑，保证背后白窗不糊字） | `#C6F4F5FC`（约 78% 不透明清透霜白微紫） |
| **窗体纯色回落底色** (`ShellFallbackBackground`) | `#131524 → #0F111D` 垂直微渐变 | `#F4F5FB → #ECEEF8` 垂直微渐变 |
| **标题栏玻璃底** (`TitleBarBackground`) | `#0EFFFFFF → #03FFFFFF` | `#AEFFFFFF → #57F6F5FE` |
| **左侧栏玻璃底** (`SidebarBackground`) | `#8F17192A → #A8111322` | `#A3F8F8FF → #B2EEEDF9` |
| **主内容区底** (`ContentRegionBackground`) | `#570C0E18` | `#75F7F8FD` |
| **浮起卡片表面** (`SurfaceCardBackground`) | `#A81D2034 → #B8161829` | `#DBFFFFFF → #D1FCFCFF` |
| **右侧信息栏底** (`RightPaneBackground`) | `#9E17192A → #BD111321` | `#B8FAFAFF → #C7F2F3FC` |
| **底栏通栏玻璃坞** (`PlayerBarBackground`) | `#13FFFFFF(0%) → #C21D1F34(36%) → #E6111321(100%)` | `#D6FFFFFF(0%) → #D1F4F4FD(45%) → #E6EBECF9(100%)` |
| **弹窗/抽屉实底玻璃** (`SurfaceElevatedBackground`) | `#F0181A2C → #F7111320` | `#F5FAFAFF → #FAF2F3FC` |
| **浮起卡片描边** (`BorderElevationBrush`) | 垂直渐变：顶 `#22FFFFFF` → 侧底 `#12FFFFFF` | 垂直渐变：顶 `#F5FFFFFF` → 侧底 `#2062589E` |
| **细分隔线 / 普通边框** (`BorderSubtleBrush`) | `#14FFFFFF` | `#1C62589E` |
| **主/次/禁用文字** (`ForegroundPrimary` / `Secondary` / `Disabled`) | `#EFF1FA` / `#9FA5C0` / `#666C87` | `#1D1E2C` / `#555974` / `#9397B0` |
| **主强调色** (`AccentPrimary` / `AccentHover` / `AccentPressed`) | `#A98CFF` / `#C2ADFF` / `#7C53F0` | `#6F42E8` / `#855CF7` / `#582CC8` |
| **强调色按钮前景** (`AccentForeground`) | `#130F26`（亮紫底配深字） | `#FFFFFF`（深紫底配白字） |
| **选中态琉璃胶囊底** (`SelectionFillBrush`) | `#38AC92FF → #217C5CFF` + 描边 `#4ABEA8FF` | `#EBFFFFFF → #C7EBE4FF` + 描边 `#4D8B5CF6` |
| **悬停态表面** (`HoverFillBrush`) | `#10FFFFFF` | `#107C5CFF` |
| **正在播放行底** (`PlayingRowFillBrush`) | 水平渐变 `#29A78BFA → #127C5CFF` | 水平渐变 `#218B5CF6 → #0FA78BFA` |
| **斜向折射微光** (`AeroSheenBrush`) | 124° 极克制微光带（峰值 `#0AFFFFFF` / `#06D8CCFF`，≤4%） | 124° 柔白折射带（峰值 `#3DFFFFFF` / `#26FFFFFF`） |
| **歌词五态不透明/高对比画刷** | 主高亮 `#C1AAFF`、副高亮 `#D7DBEC`、非活跃主 `#7C829B`、非活跃副 `#5C6179`、无时间戳主 `#CDD2E4` | 主高亮 `#6538D8`、副高亮 `#3E425C`、非活跃主 `#898EA8`、非活跃副 `#A5A9BF`、无时间戳主 `#3B3E56` |
| **危险色** (`DangerHover`) | `#FF6B6B` | `#DC2626` |

### 4.3 字体体系（`Themes/Fonts.xaml` · 优先字体栈，零体积膨胀）
- **精准光学族名 + 现代中日优先回落链**（规避 WPF 中 `Segoe UI Variable` 无统一族名导致的静默回落问题，且 0 MB 安装包体积增长）：
  - `DisplayFont`（大标题 / 页头）：`Segoe UI Variable Display, Segoe UI, HarmonyOS Sans SC, MiSans, Source Han Sans SC, Noto Sans SC, Yu Gothic UI, Microsoft YaHei UI`
  - `PrimaryFont`（正文 / 副标题 / 控件默认）：`Segoe UI Variable Text, Segoe UI, HarmonyOS Sans SC, MiSans, Source Han Sans SC, Noto Sans SC, Yu Gothic UI, Microsoft YaHei UI`
  - `SmallFont`（小字 / 徽标 / 副信息）：`Segoe UI Variable Small, Segoe UI, HarmonyOS Sans SC, MiSans, Source Han Sans SC, Noto Sans SC, Yu Gothic UI, Microsoft YaHei UI`
  - `LyricsFont`（右侧歌词面板专用，首选霞鹜文楷，未安装时平滑回落主字体栈）：`LXGW WenKai Screen, LXGW WenKai GB Screen, LXGW WenKai, LXGW WenKai GB, Segoe UI Variable Text, Segoe UI, HarmonyOS Sans SC, MiSans, Source Han Sans SC, Noto Sans SC, Yu Gothic UI, Microsoft YaHei UI`
  - `MonoFont`（快捷键按键徽章）：`Cascadia Mono, Consolas, Segoe UI`
- **等宽表格数字**：播放时间、曲目编号 `#`、列表时长与 dB 数值统一启用 `Typography.NumeralAlignment="Tabular"`，播放跳秒与列表纵向对齐零抖动。
- **五档规范样式**（保留既有 `HeaderText` / `BodyText` / `CaptionText` 键名 100% 兼容，所有 `Foreground` 改走 `DynamicResource`）：
  - `DisplayTitleText`（18px SemiBold，`DisplayFont`，专辑详情/艺术家详情大标题）
  - `HeaderText`（15px SemiBold，`DisplayFont`，页面标题、设置分组标题）
  - `SubtitleText`（13.5px SemiBold，`PrimaryFont`，右侧当前曲名、抽屉标题）
  - `BodyText`（13px Normal，`PrimaryFont`，列表与设置正文）
  - `CaptionText`（11.5px Normal `ForegroundSecondary`，`SmallFont`，副信息、时长、表头、提示）

---

## 5. 架构设计（Architecture & Components）

### 5.1 配置与 Core 边界（极简增量，100% WPF-free）
1. **`D-player.Core/Models/AppThemeMode.cs`**（新增纯值模型 + 归一化辅助，风格对齐既有 `AudioOutputMode.cs`）：
   - `public enum AppThemeMode { Dark, Light, System }`
   - `public static class AppThemeModes`：提供 `ToSettingValue(AppThemeMode)`（`"Dark"` / `"Light"` / `"System"`）与 `Parse(string?)`（大小写不敏感解析，未知/空值安全回落为 `AppThemeMode.Dark`）。
2. **`D-player.Core/Models/AlbumAccentColorCalculator.cs`**（新增纯算法辅助，100% WPF-free，便于永久纳入 `D-player.Tests`）：
   - 接收 24×24 BGRA32 像素缓冲（`ReadOnlySpan<byte>`）与 `bool isDarkTheme`，完成极暗/极亮/低饱和像素剔除、加权平均色相计算、深/浅主题饱和度/明度与 Alpha 上限钳制（深色峰值 Alpha ≤ `0x32`，浅色 ≤ `0x28`），无有效彩度时返回 `null`（触发主题默认微紫光晕回落）。
3. **`D-player.Core/Configuration/AppSettings.cs`**（仅追加 2 个向后兼容 `init` 属性）：
   - `public string ThemeMode { get; init; } = "Dark";`
   - `public bool EnableAcrylicBackdrop { get; init; } = true;`
   - **设计决策说明（默认取值由我代定，供审阅确认）**：`ThemeMode` 默认值为 `"Dark"`，确保老用户升级后打开原有深色界面不产生突兀白屏跳变，同时可在设置中一键切为「浅色」或「跟随系统」；`EnableAcrylicBackdrop` 默认 `true`，在 Win11 上直接呈现亚克力玻璃质感，低配机或偏好纯色者可在设置中关闭。
4. **`DPlayerJsonContext`**：源生成上下文已注册 `AppSettings`，新增两个原始类型属性自动生效，旧版 `settings.json` 缺省字段反序列化为上述默认值。

### 5.2 WPF 主题引擎与资源分层
目录结构规划：
```
Themes/
├── Tokens.xaml                  # 新增：圆角、间距、尺寸常量（StaticResource）
├── Palettes/
│   ├── DarkTwilight.xaml        # 新增：深色「暮紫琉璃」完整画刷与颜色字典（含旧键名别名）
│   └── LightFrost.xaml          # 新增：浅色「霜紫晴璃」完整画刷与颜色字典（键集合与深色 100% 一一对应）
├── Colors.xaml                  # 保留为兼容壳：MergedDictionaries 指向 Palettes/DarkTwilight.xaml（供设计器及孤立 STA 测试无缝兼容）
├── Fonts.xaml                   # 升级字体族与 5 档排版样式（画刷全部走 DynamicResource）
├── Controls.xaml                # 升级全套 Aero×Fluent 隐式/显式控件模板（画刷全部走 DynamicResource）
└── Icons.xaml                   # 增补 Icon.Search、Icon.Artists、Icon.Albums、Icon.PlaySolid
```

**关键原则 — `StaticResource` vs `DynamicResource` 精准划分**：
- 几何/结构类资源（`CornerRadius`、字号、`FontFamily`、`Icon.*` 几何、`Style` 模板骨架）继续走 `StaticResource`，零运行时开销；
- 所有颜色与画刷引用（含 `Controls.xaml`、`Fonts.xaml` 及所有 View/Dialog）统一走 `DynamicResource`，确保切换 `DarkTwilight.xaml` ↔ `LightFrost.xaml` 时全界面瞬间生效且无任何性能损失（`DynamicResource` 仅在字典替换瞬间通知监听者，滚动与播放热路径零开销）。

**`Views/Theming/ThemeManager.cs`（新增，WPF 壳内静态/单例协调器）**：
- 启动阶段（`App.OnStartup`，**在 `new MainWindow(...)` 之前**）：同步读取 `settings.json` 的 `ThemeMode` 与 `EnableAcrylicBackdrop`，立即挂载对应色板字典，确保首帧即正确主题、零黑白闪烁；
- 运行时状态：`ConfiguredMode`（`Dark`/`Light`/`System`）、`EffectiveTheme`（`Dark`/`Light`）、`EnableAcrylicBackdrop`（`bool`）；
- 色板切换：定位 `Application.Current.Resources.MergedDictionaries` 中当前色板字典槽位，原地替换为目标字典（不动 `Tokens`/`Fonts`/`Controls`/`Icons`）；
- 窗口注册表：以 `WeakReference<Window>` 追踪主窗口与所有已打开对话框，主题或亚克力开关变更时自动遍历活跃窗口重新应用 `WindowBackdropHelper`；窗口关闭时惰性清理失活弱引用；
- 系统主题监听：通过 `SystemEvents.UserPreferenceChanged` + 读取 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`（`0` = 深色，`1` = 浅色，读取失败兜底深色）在 `ConfiguredMode == System` 时自动切主题（经主线程 `Dispatcher` 封送）；在 `App.OnExit` 显式调用 `ThemeManager.Shutdown()` 注销静态事件，杜绝泄漏；
- 变更事件：`public static event Action<AppThemeMode>? EffectiveThemeChanged;`（供 `SpectrumView`、`AlbumAccentSampler` 等代码绘制组件订阅，注意控件 `Unloaded` 时必须退订！）。

### 5.3 Win11 原生 DWM 亚克力材质层（`Views/Theming/WindowBackdropHelper.cs`）
严守 **禁止 `AllowsTransparency="True"`** 原则。为避免 `WindowStyle="None"`（移除 `WS_CAPTION`）导致 Windows 11 拒绝为 `NoResize` 弹窗或无边框主窗绘制原生亚克力、圆角阴影与 `DWMWA_BORDER_COLOR`，**主窗口与全部 5 个弹窗统一采用 Win11 WPF 标准底座：`WindowStyle="SingleBorderWindow"` + `WindowChrome`（`CaptionHeight="32"`, `UseAeroCaptionButtons="False"`）**（我代定的工程实现方案，视觉仍为 100% 自绘无边框标题栏），并在窗口 `SourceInitialized` 及每次主题/亚克力变更时调用原生 Win32 DWM API：

1. **能力探测（纯只读、无异常外泄）**：
   - `IsWin11RoundedCornersSupported`：`Environment.OSVersion.Version >= new Version(10, 0, 22000)`；
   - `IsWin11AcrylicSupported`：`Environment.OSVersion.Version >= new Version(10, 0, 22621)` 且 `DwmIsCompositionEnabled` 为真且非禁用系统透明（读取 `HKCU\...\Personalize\EnableTransparency != 0`）。
2. **Acrylic 生效路径**（`EnableAcrylicBackdrop == true` 且 `IsWin11AcrylicSupported`，**已按用户决策采纳选项 B：全窗柔和半透**）：
   - 设置 `WindowChrome.GetWindowChrome(window).GlassFrameThickness = new Thickness(-1)`；
   - 设置 `window.Background = Brushes.Transparent` 且 `HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent`；
   - `DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE = 20, isDark ? 1 : 0)`；
   - `DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2)`；
   - `DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE = 38, DWMSBT_TRANSIENTWINDOW = 3)`（系统亚克力）；
   - `DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR = 34, colorRef)`（深色暮紫微亮描边 / 浅色霜紫柔边）；
   - 窗口根内容层 `Border` 使用 `ShellGlassOverlayBrush`（深色约 81% 不透明、浅色约 78% 不透明）并叠加低亮度 `AeroSheenBrush`，主内容卡片与右侧信息栏按 §4.2 保持轻微半透玻璃质感，全窗视觉浑然一体；半透明文本区域不强制 `ClearTypeHint`，走干净的 WPF 标准灰度抗锯齿。
3. **纯色优雅回落路径**（`EnableAcrylicBackdrop == false` 或非 Win11 22H2+ / 透明关闭）：
   - 若支持 `DWMWA_SYSTEMBACKDROP_TYPE` 则重置为 `DWMSBT_NONE = 1`；
   - Win11（≥22000）仍保留 `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND` 与 `DWMWA_USE_IMMERSIVE_DARK_MODE` / `DWMWA_BORDER_COLOR`（`GlassFrameThickness` 在 Win11 保持 `new Thickness(0, 0, 0, 1)` 或 `new Thickness(-1)` 配全不透明 `ShellFallbackBackground` 以留住原生圆角阴影；Win10 使用 `new Thickness(0)`）；
   - 窗口内容切换为不透明 `ShellFallbackBackground` + 同一克制斜向折射微光，恢复完整子像素 ClearType。
4. **最大化与多屏边界兼容**：
   - 同步核对并适配 `TitleBar.ApplyWindowState()` 在 `SingleBorderWindow + WindowChrome` 下最大化时的工作区边距（实机校验最大化 / 还原 / Win+左右分屏下无贴边裁切、无顶部白线、无四周黑边）。
5. **所有 5 个弹窗同步接入与兜底**：
   - `SettingsDialog`、`EqualizerDialog`、`ConfirmDialog`、`PromptDialog`、`AddToPlaylistDialog` 均注册到 `ThemeManager` 并启用 Win11 圆角 + 亚克力（弹窗根容器采用较高不透明度的 `SurfaceElevatedBackground`，保证对话框阅读清晰）；若个别 `NoResize` 弹窗因系统版本差异无法出亚克力，允许平滑退化为不透明 `SurfaceElevatedBackground` + 原生 `DWMWCP_ROUND` 圆角，不阻塞交付。

### 5.4 轻量封面主色氛围采样器（Core 纯算法 + WPF 极薄适配）
- **Core 层**（`D-player.Core/Models/AlbumAccentColorCalculator.cs`）：纯 C# BGRA32 像素主色采样与深/浅主题钳制逻辑（零 WPF 依赖，永久纳入 `D-player.Tests` 单元测试）。
- **WPF 层**（`Views/Theming/AlbumAccentSampler.cs`）：将 `byte[]? albumArtBytes` 通过 `BitmapImage`（`DecodePixelWidth = 24`）解码为 24×24 BGRA32 缓冲（零 LOH 分配），委托 `AlbumAccentColorCalculator` 计算目标色值后构建并冻结 `RadialGradientBrush`；内部维护极轻 LRU 缓存（容量 32，键含字节引用/内容哈希 + `isDarkTheme`），单次未命中耗时 < 1 ms；无封面或无效字节自动回落至主题默认微紫光刷（`DefaultAmbientGlowBrush`）；
- **落点**：仅用于 `TrackInfoView` 顶部封面背后与 `LibraryAlbumDetailView` Hero 头部卡片背后，不污染正文列表对比度。

### 5.5 运行时切主题零残留改造清单（关键防坑）
1. **`BoolToAccentBrushConverter`**：保留类定义避免潜在调用破坏，但 `PlayerBar.xaml` 中所有活跃态图标（随机、循环、输出设备、均衡器、播放队列）全部改为 `Path.Style` + `DataTrigger` + `{DynamicResource AccentPrimary}` / `{DynamicResource ForegroundSecondary}`，彻底杜绝切换主题后图标卡在旧色。
2. **`PlaylistView.xaml.cs` 与 `PlayQueueDrawer.xaml.cs`**：删除硬缓存 `_accentPrimaryBrush` / `_foregroundPrimaryBrush` 及直接 `title.Foreground = ...`，改为 `title.SetResourceReference(TextBlock.ForegroundProperty, isCurrent ? "AccentPrimary" : "ForegroundPrimary")`。
3. **`DropInsertionAdorner.cs` 与 `MarqueeDragSelector.cs`**：取消构造期永久冻结旧主题画刷，改为每次创建或 `OnRender` 从 `Application.Current.TryFindResource("AccentPrimary")` 读取当前主题画刷。
4. **`SystemTrayHost.cs`**：沿用既有 `DynamicResource` 托盘右键菜单，升级其资源键使其在浅色模式下同样呈现清透霜白圆角菜单，同时确保系统托盘与窗口小图标在深/浅任务栏上都清晰可辨。
5. **`SpectrumView.xaml.cs`**：订阅 `ThemeManager.EffectiveThemeChanged`（并在 `Unloaded` 退订），为深色与浅色分别准备对比度友好的紫/蓝/绿/彩虹渐变画刷（浅色下加深柱体色度，避免发白看不清）；同时顺手补齐阶段 40 遗留小项：在 `Math.Clamp` 前加 `float.IsFinite` 守卫，并在所有柱体处于静默底限时将 `MinBarHeight` 收敛至 `0`（静止暂停时不再残留一排紫色虚线点）。

---

## 6. 逐视图视觉与排版精修清单

| 视图 / 控件 | 改造要点 |
|---|---|
| **`MainWindow.xaml` & `TitleBar.xaml`** | 启用 `WindowBackdropHelper`（Win11 亚克力 + 圆角 + 边框色）；顶层叠加低亮度 `AeroSheenBrush`（`IsHitTestVisible="False"`）；`TitleBar` 左侧新增精致音符微徽标 + 标题（主窗口可微弱显示 `· 当前曲名` 或保持简洁 `D-player`，由 builder 按窄窗可读性定）；现代圆角窗控三键（关闭键悬停柔和红光）；`GridSplitter` 悬停显现极细高光引导线。 |
| **`PlayerBar.xaml` & `.Layout.cs`** | **彻底去掉外层 `Margin="16,8"` 黑缝**，改为通栏吸底半透玻璃坞 + 顶部 1px 高光边；中央 6 枚播控键收进半透玻璃胶囊坞；播放/暂停键升级为紫罗兰玻璃宝石球（上半球柔和高光 + 悬停微辉光 + 仅 `Icon.Play` 右偏 `2px` 光学居中）；进度条与音量条升级为流体发光轨道；右侧输出设备/均衡器/设置图标改用 `DataTrigger + DynamicResource`；**严格守住 `600px / 715px / 850px` 三档窄窗零碰撞约束**；保留窄窗悬停竖向音量胶囊并统一换为浮起玻璃卡片样式。 |
| **`PlaylistsSidebarView.xaml(.cs)`** | 半透玻璃侧栏；固定「音乐库 / 艺术家 / 专辑」节点改用语义图标（`Icon.Artists`、`Icon.Albums`）；活跃导航项与选中歌单改用**琉璃选中胶囊 + 左侧 3px 发光指示竖条**；「歌单」分组行将 `+ / − / 导入` 精简对齐，保留右键「扫描歌单响度」与拖拽排序。 |
| **`PlaylistView.xaml(.cs)`** | 工具栏视觉分层：「+ 添加」使用主强调按钮样式，「导入文件夹 / 导入列表 / 导出列表」使用浮起玻璃次级按钮，「清空」独立弱化靠右（仍保留三档宽窄自适应与文件夹刷新钮）；队列外框升级为 Fluent 顶光浮起玻璃卡片；**表头与数据列「标题 / 艺术家 / 专辑」全部改为左对齐**（`#` 与「时长」右对齐）；取消厚重全宽实线分隔，改用微透明行间距与圆角行高亮；行末 `×` 按钮改为**默认隐藏、行悬停时渐显**并与「时长」拉开充足间距；保留表头排序、拖拽重排、框选/多选与右键菜单。 |
| **`LibraryView.xaml` & `LibrarySearchView.xaml`** | 搜索框内置左侧 `Icon.Search` 放大镜图标，去掉外部常驻大「清空」按钮，改为输入框内右侧**有字时才显示**的圆形小 `×` 清除钮（保留 `AutomationProperties.Name="清空搜索"`）；专辑网格卡片封面改用 **`Border CornerRadius="8"` + `ImageBrush` 真正圆角裁切**（底层留占位音符容器，空封面时自然透出）+ 细微边框与悬停轻抬起 + 右下角悬停浮现快捷播放小圆球（单击直接播放该专辑，不干扰双击进入专辑详情）；艺术家列表复用统一的浮起玻璃行样式（收敛重复内联 `Style`）。 |
| **`LibraryAlbumDetailView.xaml(.cs)`** | 重构为一体的 **Hero Header 卡片**：左侧 120×120 真正圆角裁切封面，右侧垂直整合专辑标签/标题/副标题（艺术家·年份·曲数）与操作按钮行（「播放全部」主按钮 + 保持干净克制，按阶段 39 约定不放独立响度扫描按钮），卡片背后叠加 `AlbumAccentSampler` 柔和微光；下方曲目列表复用统一玻璃行样式，保持多碟 `Disc 1 / Disc 2` 分组头、框选多选与右键菜单。 |
| **`TrackInfoView.xaml(.cs)`** | 展开态封面改为真正圆角裁切（`CornerRadius="10"` + 1px 内高光边），收起/展开封面箭头收敛到封面右上角悬停浮现（收起态仍保留在右侧对齐）；采样率/输出模式（如 `96,000 Hz · 独占`）与响度均衡状态（如 `响度均衡 · 专辑 -10.1 dB`，仍严格遵循无数据时隐藏！）改用精致的**水平换行微胶囊徽标（Pill）**；面板顶部叠加 `AlbumAccentSampler` 轻柔封面氛围光；`LyricsScrollViewer` 去除硬编码 `ClearTypeHint="Enabled"` 避免半透彩边，歌词主/副行样式应用独立优先字体栈 `LyricsFont`（首选霞鹜文楷、未装时回落主字体栈），并在歌词视口上施加 4 段垂直渐变 **`OpacityMask`**（顶部/底部各约 14%–18% 透明渐隐），让滚动歌词与半透玻璃底色和封面微光无缝融合；底部 `SpectrumView` 衔接清爽、静止时无残留紫点。 |
| **`PlayQueueDrawer.xaml(.cs)`** | 升级为 Aero-Fluent 磨砂覆盖抽屉（柔和遮罩 + 左缘高光细边）；「正在播放」卡片加入迷你圆角封面缩略图与精致「插队」胶囊；列表行复用统一玻璃行样式并用 `SetResourceReference` 高亮当前曲目；悬停显露行末 `×`。 |
| **5 个对话框**（`SettingsDialog`、`EqualizerDialog`、`ConfirmDialog`、`PromptDialog`、`AddToPlaylistDialog`） | 统一升级为 Win11 圆角 + 亚克力玻璃模态窗体与顶光浮起分区卡片；`SettingsDialog` 顶部新增 **「外观」** 分区卡片（或置于「通用」卡片内靠前位置）：含 **`外观主题`** 下拉（`深色（暮紫琉璃）` / `浅色（霜紫晴璃）` / `跟随系统`）与 **`启用窗口亚克力透明效果`** 开关（Fluent Toggle 样式），修改时**实时预览**，点击「保存」落盘，点击「取消」/ `Esc` / 关闭则完整回滚主题与亚克力状态；`EqualizerDialog` 复用到统一竖直流体滑块模板（消除重复模板）。 |
| **收尾顺带修齐的阶段 40 轻微遗留项** | `SpectrumView` `float.IsFinite` 守卫；`VirtualizingTilePanel.OnItemsChanged` `Offset != 0` 守卫；`VisualTreeHelpers.PreserveMultiSelectionOnRightClick` `SelectionMode.Single` 守卫。 |

---

## 7. 交由实现阶段决定的细节（Left to the Builder）

以下工程细项已留足空间，实现阶段无需回头确认：
- 各类控件具体悬停/按下微动效时长（建议 120–160ms，优先使用轻量化 `Brush`/透明度过渡，避免对长列表容器加复杂动画）。
- `Themes/Controls.xaml` 若拆分以保持每文件清晰可控（如拆出 `Themes/ListStyles.xaml`、`Themes/ButtonStyles.xaml`），只要在 `App.xaml` 按顺序合并且不违反门禁即可（单文件严格 `< 600 LOC`）。
- `SettingsDialog` 中「外观」配置作为独立分区卡放在最上方还是合并在「通用」卡内（以滚动高度舒适、视觉节奏统一为准，且确保既有 `SettingsDialog` 高度/布局在 1080p 125%/150% DPI 下完整不溢出）。
- `TitleBar` 左侧是否显示 `· 当前曲名` 或仅显示 `微图标 + D-player`（以不与窗口窄态拥挤为准）。
- `AlbumAccentSampler` 的确切色相钳制阈值与 `SpectrumView` 四套色系在浅色模式下的微调色值（以实机深/浅双色截屏肉眼对比清晰耐看为准）。

---

## 8. 验收与验证策略

1. **自动化门禁（必过）**：
   - `tools/verify-gates.ps1 -Full`：Gate 1（Core + WPF Debug/Release + 默认全量测试）、Gate 2（Release 单文件发布）、Gate 3（WinUI 冻结壳编译 0 diff）全部通过，0 warning / 0 error。
   - `dotnet test Tests\D-player.Tests.csproj -c Debug --filter-trait Category=AudioDevice`：全部真实音频测试通过。
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1`：`M2 = 0`、`M3 = 0`、`M4` 成员数零变化、`M5`（Core + WPF `> 600 LOC`）= `0`、`M6 = none`。
2. **新增单元测试 & 孤立 STA 视觉回归校验**：
   - `Tests/D-player.Tests.csproj` 保持 100% 纯 Core / WPF-free（不加 `<UseWPF>true</UseWPF>`，不改 `.slnf`），永久纳入三组自动化测试：
     - `AppThemeModes` 解析/归一化、`AppSettings` 旧 JSON 缺省字段向后兼容反序列化、`JsonContractParityTests` 契约一致；
     - `AlbumAccentColorCalculator` 单元测试：彩色缓冲主色提取、纯黑/纯白/低饱和/空缓冲回落、深/浅 Alpha 上限钳制；
     - `ThemePaletteParityTests`（纯 `System.Xml.Linq` 解析校验）：验证 `DarkTwilight.xaml` 与 `LightFrost.xaml` 的 `x:Key` 集合 100% 镜像一致且覆盖全部既有兼容别名，杜绝漏键。
   - 孤立 STA 冒烟校验（沿用阶段 40 模式，不污染生产/测试工程）：在深色与浅色模式下加载真实 WPF `ResourceDictionary`、实例化核心视图与 5 个弹窗、测试 `AlbumAccentSampler` 真实位图解码缓存，验证无缺失资源异常、600px 窄窗 `PlayerBar` 零碰撞、切主题后图标与高亮行画刷同步更新、`SettingsDialog` 取消回滚。
3. **实机双主题多页面走查（必做 + SHA-256 数据守护）**：
   - 先对 `%LocalAppData%\D-player` 4 份文件做 SHA-256 备份；
   - 拉起 Release/Debug 真机窗口，在**深色（暮紫琉璃·亚克力）**、**浅色（霜紫晴璃·亚克力）**及**关闭亚克力纯色回落**三种状态下分别实机截屏检查：歌单页、专辑网格、专辑详情、艺术家页、播放队列抽屉、设置弹窗、均衡器弹窗、最大化与 600px 窄窗状态；
   - 退出应用并按 SHA-256 逐字节还原 `%LocalAppData%\D-player`，确认零用户数据残留。
