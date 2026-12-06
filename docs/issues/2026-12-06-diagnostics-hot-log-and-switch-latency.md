# 诊断采集路径错配、热路径日志写盘、切出微顿与 10 字变宽重绘开销

日期：2026-12-06。状态：全仓代码审查确认，纳入 PR 13 与 PR 14 修复。

## 实际证据

1. **诊断页面运行目录错配与参数降级重启风险（P1）**：
   - `manager/Shorekeeper.Manager/DiagnosticsPage.cs:15`：使用 `new RimeProcess(context.Tools)`（指向 `SettingsCenter\`）而非 `context.InstalledRunner()`（指向安装根目录）调用 `WeaselServer.exe /diagnostics`，必抛 `FileNotFoundException` 并被 `catch (IOException) {}` 静默吞掉，`runtime.json` 从未成功采集；
   - `WeaselServer/WeaselServer.cpp:70-117`、`WeaselDeployer/WeaselDeployer.cpp:154`、`WeaselSetup/WeaselSetup.cpp:243`：未识别的 `/` 开关穿透到默认重启/弹窗分支；`WeaselSkinPreview/Preview.cpp:621-695` `i += 2` 吞末尾布尔开关且加载失败弹模态 `MessageBoxW` 阻塞无头测试；
   - `WeaselUI/WeaselPanel.cpp:327, 1513` 与 `WeaselUI/SkinPackage.cpp:264`：日常输入每变宽/每次加载无条件打开 `%TEMP%\rime.weasel\render-<pid>.log` 与 `presentation-<pid>.log` 同步追加写盘；
   - `RimeSnapshots.CollectDiagnostics` 缺少 `FileShare.ReadWrite` 活动日志读取、进程提权/完整性级别、句柄物理路径、`build/*.schema.yaml` 自检、用户名脱敏及 C1c 30 秒采样导出入口。
2. **切出输入法微顿根因（P1）**：
   - `RimeWithWeasel/RimeWithWeasel.cpp:234-286, 660-778`：每次新建会话 `AddSession` 同步执行 `_PrepareSkinStyle`：双倍解码皮肤 PNG（`SkinPackage.cpp:156-197`）、重算 SHA256 与校验目标 PNG（`SkinAssetPublisher.cpp:1105-1135`）、`FlushFileBuffers` 同步刷盘 `placement.json`、编译 42 次颜色 `std::regex` 与 `rmspace` `std::wregex`；
   - `WeaselUI/WeaselPanel.cpp:1718-1727`：每次上屏结束 `OnDestroy` 释放全部已解码皮肤位图与背景缓冲，导致下一词首键重新读盘解码、缩放、算高斯模糊；
   - `WeaselTSF/LanguageBar.cpp:204-227` 每次 `GetIcon` 从磁盘 `LoadImageW` 不缓存 `HICON`；`WeaselTSF.cpp:173-186` `OnSetThreadFocus` 连续发起多次同步 IPC。
3. **约 10 个汉字（~30 字母）拼音长句卡顿双层根因（P1）**：
   - 核心层：固定 `librime 1.13.1` + 万象 `ScriptTranslation::MakeSentence` 在 32 字母起耗时呈非线性跃升（已有 `docs/benchmarks/` 基线佐证）；
   - 前端层：约 10 字起单行预编辑或整句首选宽度超过 5 候选行宽，此后每敲一字母 `base_size.cx` 递增，`m_skin_base_size == base_size` 命中率降为 0%，每键重跑全图 `DoGaussianBlur`；且 `StandardLayout.cpp:30-64` `GetTextSizeDW` 对每个候选/标签/注释把 `CreateTextLayout` 重复创建两遍。

## 影响范围与处置计划

- 诊断修复与 C1c 采样纳入 [13-diagnostics-and-bounded-sampling.md](../pr-plans/13-diagnostics-and-bounded-sampling.md)；
- 切出与变宽渲染性能优化纳入 [14-switch-in-and-width-growth-latency.md](../pr-plans/14-switch-in-and-width-growth-latency.md)。
