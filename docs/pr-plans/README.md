# PR 计划索引与执行路线图

这些文档是各独立 PR 的代码审查结论与可执行规格。接手实施任一 PR 前，先核对当前分支（`shorekeeper`）、工作区未提交文件、最新代码与关联问题单；完成后在对应计划更新提交号、CI 链接、验证证据及待用户实机验收项。

## 全局路线图（2026-12-05 分项实施与提交状态）

| 优先级 | 计划 | 当前状态 | 对应提交 | 关键实现与验证结果 |
| --- | --- | --- | --- | --- |
| **P0** | [01 版本与可靠性验收基线](01-reliability-baseline.md) | 已完成 | `d8b6ae6` | 同步 `.183` 可靠性基线（[RELIABILITY-BASELINE-20261103.md](../RELIABILITY-BASELINE-20261103.md)）与 PR 01–09 审查规格 |
| **P1** | [07 设置中心操作反馈与状态解耦](07-settings-feedback.md) | 已完成 | `03dce9d` | 抽离 `WorkspaceStatusTracker` 按根独立追踪待部署状态，修复外观刷新与页面重开覆盖“待部署”提示（托管单测通过） |
| **P0/P1** | [09 候选窗装饰避让与跨视图定位](09-candidate-occlusion-and-placement.md) | 已完成代码与隔离单测（待 CI 编译与实机体验） | `399be42` | 窄锚点 `DefaultComposingSpan` 避让右移底部艺术字、TSF 单行完整预编辑横向跨度、`placement.json` 容器只读快照发布 |
| **P1** | [02 长串输入性能基线与阶段诊断](02-long-input-baseline.md) | 已完成 | `3491787` | 修复 `librime 1.13.1` 下 `CP_ACP` 目录返回解码与前置沙箱隔离，实测并归档 15 组 / 90 轮 x64 纯核心基线 |
| **P1** | [03 长串输入热点优化](03-long-input-optimization.md) | 已完成代码与回归（待 CI 编译与实机体验） | `c7e8266` | SHA256 发布资产零每键 `last_write_time`、`GdiplusBlur` 行主序连续访存与零临时 `Bitmap`、变宽容量保留及 `growing` 预览回归 |
| **P1** | [04 词库兼容性验证与方案](04-dictionary-compatibility.md) | 已完成 | `498e018` | 完成 204,330 条萌娘词库与万象字表分类统计（99.614% 兼容）及固定 `librime 1.13.1` 隔离编译检索验证 |
| **P1** | [05 词库兼容性与订阅健壮性实现](05-dictionary-implementation.md) | 已完成 | `498e018` | 修复 `sub_moe`/`sub_moe_plain` 前缀碰撞删除误拦、支持 `script_translator@*` 与 `stem` 列、实现 `>=90%` 审阅跳过与 `InstalledHash` 追踪 |
| **P2** | [06 设计器与原生布局及字体对照](06-layout-comparison.md) | 已完成 | `ea12981` | 修正 `compare-canvas-font-facts.cjs` 路由误判，本机实测三 DPI 零网络请求对照（96/144 DPI 偏差 `0 px`，192 DPI `[-1,0] px`）并接入 CI |
| **P3** | [08 渲染后端决策验证](08-renderer-evaluation.md) | 已完成裁定 | `c7e8266` | 结合 PR 02/03 结论正式维持优化后 GDI `UpdateLayeredWindow` + DirectWrite 默认，封存实验性 DComp 迁移且不开放实验开关 |

## 第二阶段全仓审查与体验升级路线图（PR 10–16，2026-12-06）

| 优先级 | 计划 | 当前状态 | 对应提交 | 关键目标与边界 |
| --- | --- | --- | --- | --- |
| **P0** | [10 安装器安全加固与上游语言列表保护](10-installer-and-profile-safety.md) | 已完成代码与契约回归（待 CI 打包与实机验收） | `aa24dd9` | 阻断空 `WeaselRoot` 删根漏洞、补全路径引号、等待旧服务退出、非提升拉起服务、合入上游语言档案顺序保护（`TestWeaselLanguageProfile.ps1` 通过） |
| **P0/P1** | [11 IPC 安全、宿主零污染与服务端并发加固](11-ipc-security-and-server-concurrency.md) | 已完成代码加固（待 CI 原生编译回归） | `53cdfa8` | 收紧命名管道 DACL、移除宿主 `setlocale`/`ExitProcess`、修复服务端生命周期/锁/模态框死锁与 `label_format` 安全格式化 |
| **P0/P1** | [12 TSF/IME 防丢字、COM 生命周期与渲染安全](12-tsf-ui-safety-and-upstream-sync.md) | 已完成代码与上游同步（待 CI 原生编译回归） | `ebf7bcb` | 修复同步 `TfEditCookie` 丢字、COM 引用循环与野指针、`GdiplusBlur` 越界、`z<0` 图层顺序，语义同步上游至 `78ca35b` |
| **P1** | [13 诊断体系重构与 C1c 有界性能采样](13-diagnostics-and-bounded-sampling.md) | 已完成代码与托管/解析回归 | `69bed6b` | 修复 `InstalledRunner()` 路径、未知参数防误重启、`LogLevel` 门控关停热路径写盘、2MiB 活动日志脱敏与 30 秒无正文采样（单测与 `native_diagnostics_test.cjs` 全绿） |
| **P1** | [14 切出微顿与 10 字变宽 9-Slice 性能优化](14-switch-in-and-width-growth-latency.md) | 已完成代码优化（待 CI 预览基准与实机体验） | `de8e639` | 服务端缓存已发布皮肤 `UIStyle` 快照、跨销毁保留不可变位图、缓存语言栏图标、圆角阴影九宫格模板消除逐键全图模糊 |
| **P0/P1** | [15 托管核心库与离线网页设计器契约对齐](15-core-contracts-and-designer-alignment.md) | 已完成 | `efdf5ba` | 尾随斜杠归一化、空 YAML 与嵌套补丁兼容、词库/多词短语/WebDAV/精确打包修复、对齐设计器默认值与 `skin` 密度（托管/设计器/无头浏览器全绿） |
| **P0/P1** | [16 设置中心 Windows 11 Fluent 2 视觉与交互重构](16-settings-fluent2-refactor.md) | 已完成（本批提交） | 本批 `HEAD` | `.NET 10` 内置 `ThemeMode="System"`（浅/深色 + 强调色 + Win11 Mica）、横向 `SettingRow`、4 组导航+搜索、独立候选显示页、表格短语、行级红绿 Diff、可视化诊断页 |

## 推荐推进顺序

```text
  ┌─► PR 07（设置中心状态解耦：纯托管代码 + 单测，零外部阻塞，可最先快速闭环）
  │
PR 01 ─┼─► PR 09（艺术字遮挡与跨视图定位：先补窄锚点失败回归 → 确认双矩形/兜底策略 → 修复）
  │
  ├─► PR 02（前置环境隔离 + 解阻 LongInputBaseline + 阶段探针）──► PR 03（前端变宽缓存/去 stat 优化）──► PR 08（后端去留裁定）
  │
  ├─► PR 04（隔离全量万象词库实测与方案选择）──► PR 05（修复 sub_moe 前缀删除 bug + 落地兼容挂载）
  │
  └─► PR 06（修正字体脚本路由计数 + Playwright Chromium 产出三 DPI 字体对照报告）
```

## 共同工程与安全边界

- 遵循仓库 [AGENTS.md](../../AGENTS.md)：发现超出当前 PR 预期范围的新独立故障，先在 `docs/issues/` 建立证据问题单并停止盲目试错；不影响的其他模块可继续推进。
- 保留工作区既有未提交文件（`tools/SkinFileTrace/README.md` 及 `docs/issues/` 下的历史指导原稿）。
- 桌面操作、真实输入与多应用实机体验由用户本人完成；代理只做源码、日志/数据分析与隔离自动化回归，不驱动本机窗口、键鼠或切换输入法。
- 未经用户当次明确同意，不安装实验构建到本机，不重启日常 `WeaselServer`，不修改 `%APPDATA%\Rime`、`C:\Users\12877\RimeData` 或 `Program Files`，不触碰活动 `.userdb` 学习数据库。
- 配置写入须先生成备份与变更预览（`ChangeReview`），保留无关补丁，保存与部署分开。
- 凡修改 `UIStyle` IPC 序列化字段，必须成套构建前端（x86/x64）、服务、部署器与测试工具，严禁单独替换单个 DLL。

---

## 历史提交与验证记录（2026-10-30）

- `ce0b6e6`：PR 01 版本／问题／桌面清单；`71dbac2`：PR 02 工具草案与两项阻碍；`370b6dc`：PR 06 原生事实及字体草案；`41edf85`：PR 07 状态问题交接；`a1aa825`：PR 08 保留迁移门槛。各批独立提交，可分别审阅；没有创建 GitHub PR。
- 汇总源码 `0f141dd` 的[完整 CI 40991649352](https://github.com/kaiye2343/weasel/actions/runs/40991649352) 成功：61 逻辑、32 浏览器、172 托管、6 新增纯契约，既有成套原生、布局、容器、符号和打包门槛通过。
- 2026-10-31 至 2026-11-03 后续进展：`45b5329`～`dae2c79` 完成守岸人 `1.0.1` 紧凑示例与图片装饰缺省自动避让（`.183` 已获授权安装），`c65ad19` 记录实机残余艺术字遮挡与长串卡顿问题单。
- **2026-12-05 分项交付批次**（每完成一项独立原子提交，均未触碰日常 `RimeData`、未安装实验构建、保留工作区既有未提交文件不变）：
  - `d8b6ae6`（PR 01 + 计划评审）、`03dce9d`（PR 07 设置中心状态解耦）、`399be42`（PR 09 窄锚点艺术字避让与跨视图定位快照发布）、`3491787`（PR 02 长串纯核心基线解阻与 15 组实测归档）、`c7e8266`（PR 03 前端变宽热路径无损优化 + PR 08 维持 GDI 默认后端裁定）、`498e018`（PR 04/05 词库兼容实测与订阅健壮性/审阅过滤实现）、`ea12981`（PR 06 Canvas 与原生三 DPI 字体对照闭环）。本地通过 204 项托管测试、7 项长串基线契约、62 项设计器逻辑测试、32 项无头浏览器回归、10 项原生诊断解析及共享锚点契约测试；原生 C++ 双架构（Win32/x64）编译与负控制待推送 GitHub Actions 验证，实机输入体验待用户授权安装新构件后验收。
