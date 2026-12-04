# 版本与可靠性验收基线（`.183` 及代码审查更新）

本文件继承并更新 [2026-10-30 可靠性基线](RELIABILITY-BASELINE-20261030.md)，统一汇总至 `.183`（`dae2c79`）与 `c65ad19` 的最新构建、安装、实机反馈及全仓代码审查发现。不修改用户日常配置、不触碰活动学习库、不驱动桌面测试。

## 一、版本差异与证据链

| 版本／源码 | 主要变化 | 构建与自动回归 | 本机安装证据 | 桌面实机验收 |
| --- | --- | --- | --- | --- |
| `.165` / `5dff81f` | 默认外观继承原配置＋扩展词库与订阅管理 | [40172739752](https://github.com/kaiye2343/weasel/actions/runs/40172739752)；61 逻辑、32 浏览器、172 托管及原生门槛 | 2026-10-30 历史授权安装，已被 `.183` 替代 | 历史版本，见 10-31 大小与遮挡反馈 |
| `.173` / `0f141dd` | PR 01–08 首批计划、长串基线草案及交接文档 | [40991649352](https://github.com/kaiye2343/weasel/actions/runs/40991649352) 通过（新增 6 项统计契约；受阻原生路径未执行） | 未安装 | 未试用 |
| `.179` / `99ea94c` | 守岸人示例皮肤升至 `1.0.1`（紧凑文字区与艺术字内留白），新增 18 对三 DPI 尺寸对照 | [41203861322](https://github.com/kaiye2343/weasel/actions/runs/41203861322) 通过；原生警告／错误为 0 | 未单独安装；改动已并入 `.183` | 随 `.183` 试用 |
| **`.183` / `dae2c79`**（含 `d20cfe2`、`d2cdf79`） | 图片装饰缺省 `auto` 避让、无装饰保持 `native`，保留显式覆盖；新增纯几何定位微基准 | 62 逻辑、174 托管、双架构原生及默认装饰定位预览回归通过 | **2026-11-02 授权安装完成**；已启用 `shorekeeper/1.0.1/plush`；服务、x86/x64 前端及 `rime.dll` 磁盘哈希匹配完整包（注：宿主内存映像完整身份不凭磁盘路径推定） | **未通过**：仍存在底部艺术字遮挡输入文字与长串输入明显卡顿 |

## 二、问题状态与代码审查新发现索引

“自动化测试通过”仅证明对应隔离夹具成立，不自动关闭用户实机问题。

| 问题／模块 | 当前状态与证据 | 关联计划与下一步 |
| --- | --- | --- |
| [.183 底部艺术字遮挡输入文字](issues/2026-11-03-183-wordmark-occlusion.md) | **实机复现未解决**；Code Review 确认 `Composition.cpp:176` 折叠起点产出零宽锚点，使 `SkinGeometry.h:67` 将 `x=4` 的底部艺术字排除在上下避让之外 | [PR 09](pr-plans/09-candidate-occlusion-and-placement.md)：双矩形范围＋窄锚点文字框投影兜底 |
| 跨视图定位偏好与首帧重载时序 | **Code Review 静态确认**：`display.json` 未经发布或 IPC 同步，MSIX/AppContainer 可能读不到用户修改；`WeaselUI.cpp:43` 首次 `_RepositionWindow` 早于 `ReloadPlacement`，且显示中不响应 `skin-reload` | [PR 09](pr-plans/09-candidate-occlusion-and-placement.md)：同步定位参数并修正重载时序 |
| [.183 长串输入仍有明显卡顿](issues/2026-11-03-long-input-still-lags.md) | **实机复现未解决**；Code Review 新发现打字变宽导致 `WeaselPanel.cpp:1337` 静态皮肤缓存命中率近 0%（每键重跑全图 CPU 阴影高斯模糊＋两次全尺寸 DIB 分配）及每键 3～4 次磁盘 `last_write_time` | [PR 02](pr-plans/02-long-input-baseline.md) 建隔离基线 → [PR 03](pr-plans/03-long-input-optimization.md) 优化前端变宽模板缓存与去 stat |
| [新隔离性能工具目录校验阻断](issues/2026-10-30-long-input-baseline-isolation-guard.md) | 创建会话前抛错停止；需前置重定向子进程 `APPDATA`、对齐单次 `RimeSetup` 并核查中文路径 UTF-8 返回值 | [PR 02](pr-plans/02-long-input-baseline.md) |
| [历史万象性能快照缺失](issues/2026-10-30-historical-performance-fixture-missing.md) | 历史临时目录已不存在，严禁从日常 `RimeData` 抓取冒充旧快照 | [PR 02](pr-plans/02-long-input-baseline.md)：保留历史不可复现声明，使用合成语料或纯净公开快照建新基线 |
| [外观刷新覆盖待部署状态](issues/2026-10-30-settings-display-overwrites-deploy-status.md) | **静态确认扩展为 4 条路径**：除 `DisplaySaved` 覆盖外，`UpdateState`/`BuildPage` 编辑还原抹除待部署、通用页混入 `displayPanel.IsDirty`、场景恢复漏更状态 | [PR 07](pr-plans/07-settings-feedback.md)：抽离纯逻辑 `WorkspaceStatusTracker` 并单测覆盖 |
| [萌娘／万象编码兼容](issues/2026-10-25-moetype-wanxiang-code-compatibility.md) 及订阅移除前缀碰撞 | 音节差异待全量隔离验证；**Code Review 新发现** `PreviewRemove` 使用 `Contains("sub_moe")` 与 `"sub_moe_plain"` 前缀碰撞导致启用无声调版后无法移除带声调版，且精确匹配 `"script_translator"` 误拒 `@` 实例 | [PR 04](pr-plans/04-dictionary-compatibility.md) & [PR 05](pr-plans/05-dictionary-implementation.md) |
| [Headless 字体浏览器启动失败](issues/2026-10-30-headless-font-browser-startup.md) | 根因系 MSIX 沙箱内调起系统 Edge 触发命名管道断开，且 `compare-canvas-font-facts.cjs:18` 路由规则统计了非外部请求 | [PR 06](pr-plans/06-layout-comparison.md)：修正外部请求统计并使用独立 Playwright Chromium |
| 渲染后端 DComp 迁移评估 | 维持 GDI Layered Window 默认；待 PR 03 消除 GDI 变宽模糊重算后再决定是否归档实验分支 | [PR 08](pr-plans/08-renderer-evaluation.md) |
| 历史已修复／保留观察项 | C1b 探针首次构造 AV（`.158` 已修）、网页／原生命中契约分离（`.158` 已修）、默认显示覆盖（`.162` 已修）、搜索框图片容器权限（`.124` 已修） | 保留回归门槛；“问题1”若复发先采集日志再恢复 |

## 三、用户桌面验收清单（供后续新构建授权安装后填写）

由用户本人操作，代理不驱动桌面窗口、键鼠或切换输入法，不为测试清空日常词库。

环境：日期____；版本____；Windows 构建____；屏幕与缩放____；宿主程序____；输入方案____；皮肤／变体____。

| 验收项 | 操作与预期表现 | 结果／反馈 |
| --- | --- | --- |
| 底部边缘上翻与艺术字避让 | 在窗口底部输入短词与长句触发候选框自动上翻，观察 `shorekeeper 1.0.1` 底部艺术字及顶部翼饰是否不再压住正在输入的拼音／汉字 | 待新版本验收 |
| 长串连续输入流畅度 | 在记事本、浏览器、Codex 连续输入 30～80 字母长句，观察逐键候选变宽与选词上屏是否平顺无卡顿 | 待新版本验收 |
| 系统搜索框与打包应用一致性 | 在开始菜单／任务栏搜索与 MSIX 应用中输入并切换定位偏好，确认装饰正常显示且定位偏好一致生效 | 待新版本验收 |
| 设置中心状态反馈 | 保存输入修改（不部署）→ 保存刷新外观或切页放弃未保存编辑 → 确认顶部仍清晰保留“输入配置待部署”，直至点击“部署应用”成功 | 待新版本验收 |
| 词库订阅管理 | 在隔离或测试方案中验证 `moe` 与 `moe_plain` 并存时的独立启停、移除、回退及编码不兼容提示 | 待新版本验收 |
| 重启后方案与个人词频保留 | 升级或正常重启后确认仍为原万象工作／日常方案、简繁横排不变、个人学习词频与微软拼音完好 | 待新版本验收 |
