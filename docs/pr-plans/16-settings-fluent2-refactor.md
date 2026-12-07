# PR 16：设置中心（`Shorekeeper.Manager`）Windows 11 Fluent 2 视觉与交互重构

状态：已完成（`-warnaserror` 自包含发布、234 项托管单测、浅/深色 `--ui-smoke` 与 `--capture-image`、单实例命名管道激活回归全绿）｜优先级：P0/P1｜关联问题单：[2026-12-06-manager-core-contracts-and-fluent2-dark-mode.md](../issues/2026-12-06-manager-core-contracts-and-fluent2-dark-mode.md)

## 目标

采用 `.NET 10` WPF 内置官方 Fluent 2 主题（`ThemeMode="System"`，零第三方 UI NuGet 依赖，保持 `--self-contained` 单包离线发布且不改动 C++ 输入法核心），实现跟随系统浅色/深色模式、跟随系统强调色、Windows 11 Mica 云母背景（Win10 自动降级纯色）与系统设置式横向卡片行，并同步完成导航重组、独立候选显示页、表格化短语、行级高亮 Diff、可视化健康诊断页与异步并发加固。

## 实施范围

1. **原生 Fluent 2 主题与云母背景适配**：
   - 在 `App.xaml` 启用 `ThemeMode="System"`，彻底清理覆盖原生外观的旧版隐式 `ControlTemplate` 及硬编码浅色画刷（`#F5F6F8`、`#FAFBFC`、`White`）；
   - 代码创建的卡片、边框、文本与语义横幅全部改用 `SetResourceReference`（`DynamicResource`）绑定系统 Fluent 资源键，支持运行期实时切换浅/深色与系统强调色；
   - 窗口在 Windows 11 启用原生 Mica 背景并在 Windows 10 / Server 2022 自动回退系统主题底色；修复 `--capture-image` 在透明云母窗口下的主题底色合成与标题栏高度补偿，扩展 `--ui-smoke` 覆盖浅色与深色模式渲染校验。
2. **信息架构重组与系统设置式横向卡片控件**：
   - 实现可复用 `SettingRow`（左侧图标 + 标题 + 副标题说明，右侧开关/下拉/步进器/按钮）与 `SettingExpander` 折叠卡片；
   - 左侧导航重组为 4 大分组（输入与方案、外观与候选、词库与同步、系统与维护）+ 顶部设置项搜索过滤框；
   - 拆出独立“候选窗与显示”页（从“皮肤与外观”中解耦候选个数、横竖排、字号、DPI 密度、位置偏好与遮挡避让），根据活动页自动隐藏无关的顶部 `ScopeSelector` 与底部 `Save/Preview` 栏。
3. **高阶编辑器、行级 Diff、可视化诊断页与并发健壮性**：
   - 快捷短语升级为双列可增删表格 + 批量编辑切换；快捷键提供常用预设胶囊与按键录制；字号/候选数采用数值步进器；
   - `ChangeReview` 升级为单栏统一红绿行级高亮 Diff 审阅视图，并将 `ScenePage` 纳入 `ChangeReview` 预览与 `ScopeSelector` 刷新；
   - 重构“健康与诊断”页：顶部三项状态指示卡 + 一键导出诊断包 + C1c 30 秒性能采样开关 + 可折叠详情；
   - 加固 `ManagerContext.Run` 全局忙态锁、`MainWindow.Reload()` 失败原子回滚、多连接带超时单实例命名管道及 `RimeProcess.RunAsync` 超时取消。

## 验收标准

- `dotnet build -warnaserror` 零警告、`Shorekeeper.Tests` 全绿、`--self-contained` 单目录发布成功、`--ui-smoke`（含浅/深色切换与 `--capture-image`）及 `test-settings-instance.ps1` 全部通过。
