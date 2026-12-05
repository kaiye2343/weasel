# PR 02：可重复长串基线工具与隔离实测结果

## 最新解除阻碍与实测结果（`.183` 后基线闭环）

已查明并解除 [隔离问题单](issues/2026-10-30-long-input-baseline-isolation-guard.md) 的两项底层根因，并在前置重定向进程环境（加载 `rime.dll` 前将 `APPDATA`、`LOCALAPPDATA`、`TEMP`、`TMP` 强制指向本次输出的 `sandbox-env` 空目录）下跑通全部 15 组 × 6 轮（1 预热 + 5 测量 = 90 轮独立学习试验）：

1. **路径编码不对称根因**：Windows MSVC 编译的 `librime 1.13.1` 在 `RimeTraits` 中通过 `std::filesystem::u8path` 接收 UTF-8 路径，但其 `RimeApi::get_user_data_dir_s`（offset 736）内部调用 `std::filesystem::path::string()` 以进程 `CP_ACP`（中文 Windows 下 `dotnet.exe` 无 UTF-8 manifest 时为 CP936 GBK）输出字节串；原代码对非 ASCII 工作区目录（含 `输入法`）直接用 UTF-8 解码产生替换字符 `\uFFFD` 导致路径比对失败。现优先尝试严格无损 UTF-8、回退严格 `MB_ERR_INVALID_CHARS` 的 `CP_ACP` 解码，同时对齐 `tests/rime_learning_test.cpp` 全进程单次 `RimeSetup` 约定。
2. **未导出符号根因**：`librime 1.13.1` 顶层未导出 `RimeGetVersion` C 符号，改为经 `rime_get_api()`（offset 584）读取版本字符串（实测返回 `"1.13.1"`），并在 `SelfTest()` 新增 9 项 x64 `rime_api_1.13.1.h` 结构体大小与字段偏移契约校验。

### 合成夹具实测核心基线（`librime 1.13.1`，SHA256 `2D8F1BC...C45B`，源码 `399be42`）

原始完整报告保留于本机 `.tools/long-input-baseline/pr02-baseline-c9522d2b/report.json`（全程 7.55s，峰值工作集 70.6 MiB，`sandbox-env/appdata` 确认零 `.userdb` 逃逸，跨轮候选与注释语义差异全部为 `0`）：

| 用例 (`caseId`) | 长度 | 样本数 | `Core` P50 (ms) | `Core` P95 (ms) | `Core` Max (ms) | 末键 `Core` P50 (ms) | 末键 `Core` P95 (ms) | 语义差异 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `greeting-repeat` | 8 | 40 | 0.0294 | 0.0647 | 0.1952 | 0.0298 | 0.0647 | 0 |
| `greeting-repeat` | 16 | 80 | 0.0347 | 0.0996 | 0.1228 | 0.0449 | 0.1228 | 0 |
| `greeting-repeat` | 32 | 160 | 0.0498 | 0.1948 | 0.2127 | 0.0815 | 0.2127 | 0 |
| `greeting-repeat` | 64 | 320 | 0.0867 | 0.1600 | 0.2799 | 0.1587 | 0.2787 | 0 |
| `greeting-repeat` | 128 | 640 | 0.1676 | 0.2938 | 0.5637 | 0.3184 | 0.3397 | 0 |
| `sentence-repeat` | 8 | 40 | 0.0233 | 0.0502 | 0.0875 | 0.0338 | 0.0435 | 0 |
| `sentence-repeat` | 16 | 80 | 0.0585 | 0.1651 | 0.3214 | 0.0952 | 0.1376 | 0 |
| `sentence-repeat` | 32 | 160 | 0.1106 | 0.2327 | 0.3474 | 0.2087 | 0.2413 | 0 |
| `sentence-repeat` | 64 | 320 | 0.1677 | 0.3607 | 0.6807 | 0.2297 | 0.3607 | 0 |
| `sentence-repeat` | 128 | 640 | 0.2919 | 0.6952 | 1.4513 | 0.6060 | 1.3135 | 0 |
| `homophone-repeat` | 8 | 40 | 0.0430 | 0.0911 | 0.0938 | 0.0687 | 0.0832 | 0 |
| `homophone-repeat` | 16 | 80 | 0.0627 | 0.1411 | 0.2041 | 0.0661 | 0.0756 | 0 |
| `homophone-repeat` | 32 | 160 | 0.1022 | 0.2461 | 1.1427 | 0.1732 | 0.3447 | 0 |
| `homophone-repeat` | 64 | 320 | 0.1068 | 0.3920 | 0.9976 | 0.2097 | 0.9976 | 0 |
| `homophone-repeat` | 128 | 640 | 0.1209 | 0.2351 | 0.4302 | 0.2314 | 0.3088 | 0 |

> 注：以上数据仅代表固定小型合成夹具的核心 `RimeProcessKey` 耗时，不代替完整万象大词典＋Lua＋语法模型负载，也不包含 Weasel IPC 与候选窗绘制耗时。旧万象静态快照缺失声明见 [资料问题单](issues/2026-10-30-historical-performance-fixture-missing.md)，不从日常 `RimeData` 提取冒充旧快照。

---

## 历史记录（2026-10-30 首轮状态）

**工具草案已编译，原生测量受阻，没有新的 P50/P95 结果。** 6 项纯统计和候选语义契约通过；首次原生运行在创建会话前被严格资料目录检查阻止，详见[隔离问题单](issues/2026-10-30-long-input-baseline-isolation-guard.md)。遵循 AGENTS 交接规则，不重试或绕过该保护。

旧万象静态快照已缺失，另见[资料问题单](issues/2026-10-30-historical-performance-fixture-missing.md)。旧报告保留为历史，不能拿本轮小夹具与 2026-10-18 的完整万象耗时做前后对照。

## 复用与实际调用边界

CodeGraph 核对 `RimeWithWeaselHandler::ProcessKeyEvent` 的核心 scope 只包围 `rime_api->process_key`，其后 `_Respond` 和 `_UpdateUI` 在外；IPC 的 `_SendMessage` scope 包含服务端处理，不能与核心简单相加。已读旧 `CandidateProbe.cs` 的官方 C API 边界、`tests/rime_learning_test.cpp` 的独立资料／维护接口和现有探针说明。

新工具只复用这些已知接口与隔离方法，不改生产探针、不实现 C1c、不开启日常服务采样。C ABI 路径校验仍需高级模型确认。现有前端合成基准和原生阶段探针继续作为独立证据，不串成伪造端到端时间。

## 固定输入与拟执行方法

- 核心：x64 librime 1.13.1，强制固定 SHA256 `2D8F1BC3737635A11D9FB1BFCA4DC9E70533633930A8A0142A81CA879C39C45B`；不读取安装目录作为默认依赖。SDK／artifact 外部文件由执行者明确提供。
- 资料：只接受仓库 `tests/long-input-fixture` 的四个固定文件。合成 `baseline` 方案／词典 1.0，包含原生组句与用户学习能力，不含万象、Lua、语法模型或真实用户补丁。**这是独立夹具，不是关闭现有万象功能来跑分。**
- 语料：重复 `nihao`、`woxiangzaizhelishuruyijuchangyidianzhongwen`、`shijieshangderenming`，目标 8／16／32／64／128 个 ASCII 字母。均为版本化合成语料，不采集真实输入。
- 部署在一次性 builder，编译索引复制到专用 static。每案例／长度默认 1 轮预热、5 轮测量，每轮创建新的空学习目录和会话；不提交选词，结束清空 composition 并释放 session。预热也用独立空学习库，DLL、进程和 OS 缓存不重置，不冒称冷缓存测试。
- 保存原始逐键 API 时间、候选内容、注释和顺序、返回处理状态、页号与高亮；只含合成资料。提取、摘要、序列化和文件 IO 均不计入核心／取 context API 时间。
- 统计最近秩 `ceil(p*n)-1`：每个案例／目标长度合并该组重复的全部逐键样本，分别 P50／P95／min／max；同时保留每轮统计与最后一个按键的跨轮分布。不能把目标长度组的所有前缀按键 P50 当作“第 128 键”的延迟。仅 5 个最后键样本时 P95 等于最大值，样本量明显有限。
- 运行输出记录完整源码号、原始资料和编译资料哈希、实际核心版本、OS、运行时、CPU／位宽、计时器频率、预热和重复参数、顺序及全进程峰值 working set。峰值含部署／预热／报告分配，不表示每键保留内存。
- 同案例、长度跨测量轮比较候选内容／注释／顺序、处理返回、页号和高亮；差异保留报告但拒绝性能比较。静态资料及源夹具运行前后哈希须保持一致。无候选、未处理按键、超时或缺轮均不能算成功数据。

这些是实现契约，尚未得到原生运行验证；尤其部署、候选读取及路径 ABI 不能仅靠编译视为正确。每轮最多 8 分钟，外部 CI 还应提供进程超时。输出只允许仓库 `.tools/long-input-baseline` 的全新子目录，不清理旧结果。

## 阶段可测性

| 阶段 | 当前工具接口 | 当前实际结果 |
| --- | --- | --- |
| 核心计算 | 单次 `RimeProcessKey` 前后单调时间 | 尚未执行 |
| 读取 context | 单次 `RimeGetContext`，不含 Weasel 响应序列化 | 尚未执行 |
| 提取候选 | 托管字符串复制和 `RimeFreeContext`，单独计时 | 尚未执行 |
| Weasel 响应／IPC | 未创建 Weasel 服务、管道或响应解析链 | unavailable |
| 布局／资源／绘制 | 不创建 HWND、不初始化皮肤或渲染器 | unavailable |
| 呈现完成／应用端输入 | 没有真实按键到扫描输出测量 | unavailable |

不向 unavailable 阶段填 0，也不把核心与历史不同机器前端数字相加。托管调用和系统负载属于测量局限。

## 命令与验证记录

需要 .NET 10 SDK，以下命令在仓库根执行。首次运行需先由高级模型解除隔离问题：

```powershell
dotnet run --project tools/LongInputBaseline -c Release -- --self-test
# 原生路径当前受阻，不作为可用性能入口宣传：
./tools/run-long-input-baseline.ps1 -EngineDll <已核对摘要的x64核心文件> -Warmup 1 -Repeats 5
```

2026-10-30 本机 SDK 10.0.402：restore（无第三方包、NuGetAudit=false）及 Release 编译通过；`--self-test` 输出 `PASS 6 baseline statistics and candidate-order contracts`。原生调用一次即失败，原始信息见问题单，未取得任何有效组。没有安装、重启服务、修改日常资料或测试桌面。

PR 03：当前热点历史证据在外部 librime `MakeSentence → Dictionary::Lookup → Table::Query`，本仓库固定二进制不提供安全局部修改及收益证据。基线受阻期间不启动缓存／算法改动，不关闭组句、学习或模型制造收益。
