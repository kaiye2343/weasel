# PR 02：长串输入性能基线与阶段诊断

状态：已完成原生目录隔离修复、x64 ABI 校验与 90 轮隔离核心基线采集（见 `docs/LONG-INPUT-BASELINE-20261030.md`）｜优先级：P1｜依赖：PR 01

## 目标

1. 解除 `tools/LongInputBaseline` 在创建会话前的原生用户目录隔离校验阻碍，产出固定 `librime 1.13.1` 在短串／长串输入下的可重复逐键基线（P50/P95/P99/Max 与候选语义一致性）。
2. 为长串实机卡顿（见 [长串卡顿问题单](../issues/2026-11-03-long-input-still-lags.md)）建立**默认关闭、有界、不采集输入正文**的跨阶段诊断入口，区分「核心 `CoreProcessKey` 查表组句」「IPC 往返」与「前端 `Layout` / `ResourcePrepare` / `PaintSubmit`」各自的真实耗时。

## 代码审查发现

1. **`tools/LongInputBaseline/NativeRime.cs` 与 `tests/rime_learning_test.cpp` 的关键差异**：
   - 工作区路径 `E:\code\输入法\...` 含非 ASCII 中文字符。`NativeRime.cs:40,48-49` 将包含反斜杠与中文的 `Path.GetFullPath(user)` 按 UTF-8 传入 `RimeSetup` / `RimeInitialize`，再将 `RimeGetUserDataDir()` 返回指针按 `Marshal.PtrToStringUTF8` 解码并与 `Path.GetFullPath(user)` 比较，失败时未输出实际返回字节长度或路径规范化差异（脱敏后），导致根因不可见。
   - 在 CI 已通过的 `tests/rime_learning_test.cpp:71-73,34-43` 中，`api->setup(&setup)` 在整个进程生命周期中**仅调用一次**（只传 `app_name` 与 `min_log_level`），随后每次切换隔离目录仅调用 `api->initialize(&traits)` 并在结束时 `api->finalize()`；而 `Program.cs:62,79` 先以 `builder` 目录调用 `RimeSetup` + `RimeInitialize`，随后在 30 个 trial 中不调 `RimeSetup` 反复 `RimeInitialize(shared, user)` / `RimeFinalize()`。需核实 `librime 1.13.1` 中 `RimeSetup` 首次写入的全局路径/glog 状态是否与后续 `RimeInitialize` 冲突。
   - 当前 `NativeRime.Open` 在调用 `RimeInitialize` **之后**才检查 `RimeGetUserDataDir()`。若 `RimeTraits` ABI 偏移不符导致 `user_data_dir` 读取为空，`librime` 在 `RimeInitialize` 内部可能回退读取进程环境变量 `%APPDATA%\Rime`。因此必须在加载 `rime.dll` **之前**先在子进程级别将 `APPDATA`、`LOCALAPPDATA`、`TEMP`、`TMP` 重定向到本次隔离输出树下的受控空目录，从根本上保证初始化前即物理隔离于日常资料。
2. **生产性能探针 `include/WeaselPerformance.h` 缺少受控采集闭环**：
   - 埋点已存在于 `RimeWithWeasel.cpp:359`（`CoreProcessKey`）、`:996`（`ContextResponse`）、`WeaselClientImpl.cpp:212`（`IpcRoundtrip`）、`WeaselPanel.cpp:269`（`Layout`）、`:133,737`（`ResourcePrepare`）和 `:1264`（`PaintSubmit`），以及 6 个资源/帧计数器。
   - 但 `GetProcessProbe()` 是进程内单例且**默认关闭**；正式 `WeaselServer.exe` 与客户端 `weasel.dll` 没有任何安全的启停和报告导出入口，因此目前只靠 `WeaselSkinPreview.exe --performance-test` 测无核心的预览窗口，无法测出真实打字时核心与前端谁占大头。
   - 注意计时嵌套关系：`IpcRoundtrip` 包含服务端 `CoreProcessKey + ContextResponse`；`DoPaint`（`PaintSubmit`）内部可能触发缩放（`ResourcePrepare`），报告中必须显式标注嵌套关系，禁止直接求和当作端到端延迟。

## 实施步骤

### 阶段 1：C ABI 校验与前置进程环境隔离

1. 编写小型原生 C++ ABI 校验夹具（直接 `#include <rime_api.h>`），静态断言或输出 x64 下 `sizeof(RimeTraits)`、`RIME_STRUCT_INIT` 后的 `data_size` 以及 `shared_data_dir`、`user_data_dir`、`min_log_level`、`log_dir`、`prebuilt_data_dir`、`staging_dir` 的精确 `offsetof`，与 C# `Marshal.SizeOf<NativeRime.Traits>()` 和 `Marshal.OffsetOf` 逐项比对，纳入自动化测试。
2. 在 `tools/run-long-input-baseline.ps1` / `Program.cs` 启动独立子进程时，在加载 `rime.dll` 前强制将子进程的 `APPDATA`、`LOCALAPPDATA`、`USERPROFILE` 重定向至 `.tools/long-input-baseline/<run-id>/sandbox-env`，并验证这些哨兵目录在运行前后无意外残留，彻底杜绝触碰日常 `C:\Users\12877\RimeData` 或 `%APPDATA%\Rime`。
3. 对齐 `tests/rime_learning_test.cpp` 的官方调用契约：进程内仅调用一次 `RimeSetup`（设置 `app_name`、`min_log_level` 和隔离 `log_dir`），并在纯 ASCII 隔离路径与含中文字符隔离路径下分别实测 `RimeInitialize` + `RimeGetUserDataDir()` 的原始返回字节及规范化比较；若发现分隔符（`/` vs `\`）或编码差异，基于实测证据修正封送或规范化路径对比（拒绝符号链接/重解析点）。

### 阶段 2：建立合成语料与可重分发方案基线

1. 在隔离校验通过后，运行固定 `librime 1.13.1`（校验 SHA256）对 `tests/long-input-fixture` 执行短串（4/8/16 键）与长串（32/64/96/128 键）预热与多轮测量，生成 `report.json`（含 P50/P95/P99/Max、末键耗时、候选摘要校验）。
2. 针对 [历史万象快照缺失单](../issues/2026-10-30-historical-performance-fixture-missing.md)：绝不读取本机日常 `RimeData` 伪造旧基线；支持可选传入公开可重分发、去个人化的纯净万象 Release 包目录建立「新万象隔离核心基线」，与合成夹具分开报告。

### 阶段 3：有界、无正文的生产阶段探针契约（供 PR 03 前后对照）

1. 设计并实现默认关闭、最长不超过 120 秒、样本数上限 `65536` 的诊断采样开关（例如仅通过设置中心「诊断页」显式发起一次性限时采样并到期自动结束，输出固定 JSON Schema 的 `WeaselPerformance::WriteReport` 汇总统计）。
2. 严格隐私与协议红线：只输出阶段样本数、丢样数、P50/P95/Max（毫秒）、计数器数值、PID/位宽/DPI/场景标识与源码哈希；**严禁记录任何按键码、输入拼音、候选词文本或个人路径**；不改变常规按键 IPC 消息体。

## 涉及文件

- `tools/LongInputBaseline/NativeRime.cs`、`tools/LongInputBaseline/Program.cs`、`tools/run-long-input-baseline.ps1`
- `tests/` 下新增 `rime_abi_layout_test.cpp`
- （阶段 3 获准实施时）`include/WeaselPerformance.h`、`WeaselServer/`、`WeaselIPC/`、`manager/Shorekeeper.Manager/DiagnosticsPage.cs`

## 验收标准

- C/C# `RimeTraits`、`RimeContext`、`RimeCandidate` ABI 偏移测试 100% 匹配。
- `LongInputBaseline` 在含中文路径与 ASCII 路径的隔离环境下均完整跑通，候选语义跨轮 0 差异，运行期间日常资料目录零访问。
- 明确标注各阶段可测范围与嵌套边界，不把合成核心耗时冒充桌面端到端延迟。

---

## 历史批次记录（2026-10-30）

[方法、实现入口与结果边界](../LONG-INPUT-BASELINE-20261030.md)。旧万象临时快照缺失，新工具固定合成资料、核心摘要、统计和候选语义，6 项纯契约通过。首次原生运行在创建会话前因资料目录校验被阻止，已独立建单并停止该路径。不能标记性能基线验收完成或进入 PR 03 优化。

本批提交 `71dbac2`，纯契约在汇总 [CI 40991649352](https://github.com/kaiye2343/weasel/actions/runs/40991649352) 再次通过；CI 不执行受阻原生路径，成功构建不提供新的核心 P50/P95。
