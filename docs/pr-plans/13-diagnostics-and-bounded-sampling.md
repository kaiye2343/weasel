# PR 13：诊断体系重构与 C1c 有界性能采样打通

状态：已完成代码与托管/解析回归（提交 `69bed6b`，待 CI 原生探针回归与实机验收）｜优先级：P1｜关联问题单：[2026-12-06-diagnostics-hot-log-and-switch-latency.md](../issues/2026-12-06-diagnostics-hot-log-and-switch-latency.md)

## 目标

修复设置中心诊断导出路径错误与原生命令行降级误重启，关停日常输入热路径磁盘日志，补齐高价值运行时自检，并打通无输入正文的 C1c 有界性能采样导出。

## 实施范围

1. **修复诊断调用链与 CLI 参数安全**：
   - `DiagnosticsPage` 改用 `context.InstalledRunner()` 调用 `WeaselServer.exe /diagnostics` 并校验 `runtime.json` 输出与存活 `pid`；
   - `WeaselServer.cpp`、`WeaselDeployer.cpp`、`WeaselSetup.cpp` 对未识别 `/` 或 `-` 参数返回明确非零退出码，绝不落入默认重启服务或弹 GUI 分支；
   - 修复 `WeaselSkinPreview/Preview.cpp` 命令行缺值吞参问题，并在自动化/无头模式下将模态 `MessageBoxW` 改为标准错误/日志输出与非零退出码。
2. **关停日常热路径日志与门控（合入上游 `0ffd4f1`）**：
   - 支持注册表 `LogLevel` 门控；默认关闭 `WeaselPanel.cpp` 与 `SkinPackage.cpp` 在日常渲染中的 `render-*.log` / `presentation-*.log` 同步磁盘追加，仅在显式诊断环境变量或预览测试开启时输出。
3. **诊断包信息补全与 C1c 30 秒采样**：
   - `RimeSnapshots.CollectDiagnostics` 使用 `FileShare.ReadWrite | FileShare.Delete` 采集当日活动日志尾部，补充服务/客户端进程提权与完整性级别、句柄物理路径、`build/*.schema.yaml` 与 `.bin` 编译产物完整性检查及用户目录路径脱敏选项；
   - 接入已有 `WeaselPerformance` 有界环形缓冲，提供手动开启 30 秒自动关闭、仅含阶段耗时与尺寸计数（零按键码与候选正文）的性能采样导出。

## 验收标准

- 托管单测验证 `CollectDiagnostics` 在占用锁文件、路径脱敏与编译缺失检测下的结构化输出；`native_diagnostics_test.cjs` 与 `test-native-performance-probe.ps1` 全部通过。
