# PR 07：设置中心操作反馈与状态模型解耦

状态：待实施（Code Review 已补齐全部 4 条状态丢失路径，可纯托管代码闭环验证）｜优先级：P2（独立无阻塞，可随时先行落地）｜依赖：无

## 目标

彻底解耦设置中心的「Rime 输入配置状态（按配置根隔离）」「候选外观显示状态（全局 `ShorekeeperWeasel`）」与「当前页面未保存编辑脏标记」，消除状态条提示互相覆盖或切页丢失的问题，并通过纯 C# 单元测试完整覆盖全部状态流转。

## 本次代码审查发现（完整漏洞清单）

此前 [问题单](../issues/2026-10-30-settings-display-overwrites-deploy-status.md) 仅记录了第 1 条路径；本次通读 `manager/Shorekeeper.Manager/*.cs` 确认共有 **4 条独立的状态失真路径**：

1. **外观保存直接覆盖输入待部署状态（`MainWindow.xaml.cs:32-33`）**：
   - `ConfigurationSaved` 将单一 `SaveState.Text` 设为 `"已保存待部署"`，而 `DisplaySaved` 无条件覆写同一个 `SaveState.Text` 为 `"已应用"` 或 `"外观已保存待刷新"`，导致尚未部署的 Rime 配置在界面上变成“已应用”。
2. **任意编辑还原或切页放弃会静默抹除“已保存待部署”（`MainWindow.xaml.cs:65-69, 107`）——新发现**：
   - `UpdateState()` 逻辑为：`if (page.IsDirty) SaveState.Text = "尚未保存"; else if (SaveState.Text == "尚未保存") SaveState.Text = "已载入 · 未修改";`，`BuildPage()` 也有相同的字符串判断。
   - **复现链**：用户保存方案修改（变成 `"已保存待部署"`）→ 在任一页面勾选再取消勾选某个开关（或切页时点击“放弃修改”）→ 脏时变成 `"尚未保存"`，还原后直接回退成 `"已载入 · 未修改"`，**之前的待部署记录凭空消失**！
3. **通用页将全局外观脏状态混入 Rime 配置页接口（`SettingsPage.cs:80-84`）**：
   - `SettingsPage("general")` 的 `ISettingsPage.IsDirty` 写成了 `editors.Any(...) || displayPanel?.IsDirty == true`。不仅修改外观会污染 Rime 配置状态，而且当用户同时改了上方的通用 Rime 选项和下方的候选显示偏好时，点击底部“保存配置”会抛异常阻断，体验割裂。
4. **场景恢复内部执行了部署却未更新部署状态（`ScenePage.cs:40`）**：
   - `RimeSnapshots.RestoreProfileAsync` 内部实际写入了配置并调用了 `runner.RunAsync("deploy")` 和 `"sync"`，但既未通知 `context` 已完成部署，也未处理中途部署失败时的待部署残留提示；此外 `MainWindow.Deploy`（`:121`）在抛错时依赖旧 `SaveState.Text`，而切换 `RimeDirectory`（`:76`）再切回原目录时也会丢失原目录尚未部署的内存标记。

## 实施步骤

### 1. 在 `Shorekeeper.Core` 抽离纯逻辑状态机（无 WPF 依赖）

新增可独立单测的 `WorkspaceStatusTracker`（或 `SettingsStatusModel`），维护三个正交维度：
- **输入配置部署状态（按规范化 `RimeRoot` 字典索引）**：
  - `UnchangedSinceOpen`（本次会话未改过该根的 Rime 配置；注意不虚报进程启动前的外部未部署修改为“已部署”，统一表述为“未修改”或如实存在持久化待部署标记时提示“待部署”）
  - `PendingDeploy`（已通过设置页、词库合并、扩展订阅启停/更新、创建场景、配置恢复写入该根，尚未成功执行 `deploy`）
  - `Deployed`（本次会话已对该根成功执行 `deploy` 且此后无新配置写入）
- **外观状态（全局外观根）**：
  - `Unchanged` / `Applied`（`skin-reload` 成功）/ `SavedPendingService`（服务未运行，已保存待下次启动加载）
- **当前活动页面未保存修改**：
  - 细分为 `HasUnsavedInputEdits` 与 `HasUnsavedDisplayEdits`。

由纯函数 `FormatSummary(currentRoot, hasUnsavedInput, hasUnsavedDisplay)` 组合生成清晰、不丢失重要警告的状态栏文案，例如：
- 同时存在输入待部署 + 外观已应用：`输入配置待部署 · 外观已应用`
- 存在输入待部署 + 当前页又有新未保存修改：`尚未保存（另有已保存修改待部署）` → 放弃当前编辑后自动恢复为 `已保存待部署`！

### 2. 梳理并接入全部状态变更出口

1. `MainWindow.xaml.cs`：移除所有对 `SaveState.Text == "..."` 的反向字符串判断；绑定 `WorkspaceStatusTracker` 渲染状态条；切换 `RimeDirectory` 时按规范化路径读取对应根的 `PendingDeploy` 状态；`Deploy` 仅在 `RunAsync("deploy")` 成功后调用 `MarkDeployed(context.Root)`（失败保留 `PendingDeploy`）。
2. `SettingsPage.cs` / `DisplaySettingsPanel.cs`：保持 `CanDiscard()` 在切页/关闭窗口时仍然保护未保存的外观编辑不丢失，但将 `IsInputDirty` 与 `IsDisplayDirty` 区分上报给 `WorkspaceStatusTracker`。
3. `ScenePage.cs`：
   - 创建场景、导入场景词库 → `MarkInputSaved(context.Root)`（保持现状）；
   - `RestoreProfileAsync`：先记录文件恢复（若后续 `deploy` 失败则处于 `PendingDeploy`），全部 `deploy` + `sync` 成功后标记 `MarkDeployed(context.Root)`。
4. `BackupPage.cs`、`DictionarySubscriptionPage.cs`、`SkinPage.cs`：核对所有写入与刷新回调，确保仅改变已挂载词库或 `*.custom.yaml` 时标记 `PendingDeploy`（仅下载未挂载词库到缓存目录不误标待部署，保留现有 `:77` 的精确判断），`SkinPage` 启用/导入激活皮肤后同步更新外观状态。

### 3. 编写完整自动化回归

在 `manager/Shorekeeper.Tests/SettingsTests.cs` 新增纯状态流转单测矩阵：
1. 输入保存待部署 → 外观保存成功（`applied=true`）与失败（`applied=false`）→ 输入仍保持 `PendingDeploy`；
2. 输入保存待部署 → 页面产生未保存编辑 → 还原编辑或切页放弃修改 → 状态恢复为 `PendingDeploy`（修复本次新发现的抹除漏洞）；
3. 配置根 A 保存待部署 → 切换到配置根 B → 再切回配置根 A → 根 A 仍显示 `PendingDeploy`；
4. 部署失败抛错时保留 `PendingDeploy`，部署成功后转为 `Deployed`；
5. 订阅仅下载不挂载不触发 `PendingDeploy`，挂载到方案触发 `PendingDeploy`；
6. 场景恢复中途部署失败转为 `PendingDeploy`，完整成功转为 `Deployed`。

## 涉及文件

- 新增 `manager/Shorekeeper.Core/WorkspaceStatusTracker.cs`（或放入 `SettingsModules.cs`）
- `manager/Shorekeeper.Manager/ManagerContext.cs`、`MainWindow.xaml.cs`、`SettingsPage.cs`、`DisplaySettingsPanel.cs`、`ScenePage.cs`、`SkinPage.cs`
- `manager/Shorekeeper.Tests/SettingsTests.cs`

## 验收标准

- `dotnet run --project manager/Shorekeeper.Tests -c Release -- .` 全部通过（含新增状态矩阵单测）。
- 设置中心 Release 发布与隔离 `--ui-smoke` 冒烟测试通过，0 警告／0 错误。
- 不改变任何 Rime YAML 生成格式、备份机制或默认外观；实机交互由用户验收。

---

## 历史批次记录（2026-10-30）

现有值来源、变更预览、备份、分开保存／部署及失败回退入口已存在，不重复实现。静态发现 `DisplaySaved` 无条件覆盖输入“已保存待部署”状态，已建[问题单](../issues/2026-10-30-settings-display-overwrites-deploy-status.md)，按 AGENTS 停止该项修复。尚无桌面复现或新状态回归结果。
