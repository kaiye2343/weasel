# IPC 命名管道权限过宽、宿主进程全局污染与服务端并发隐患

日期：2026-12-06。状态：全仓代码审查确认，纳入 PR 11 修复。

## 实际证据

1. **命名管道权限过宽与实例抢占风险（P0）**：
   - `WeaselIPCServer/SecurityAttribute.cpp:35-73` 与 `WeaselIPC/PipeChannel.cpp:111-114`：SDDL 对 `WD`（Everyone）与 `AC`（ALL_APP_PACKAGES）授予 `FA`（`SDDL_FILE_ALL`，含 `WRITE_DAC`、`WRITE_OWNER`、`FILE_CREATE_PIPE_INSTANCE`），未加 `FILE_FLAG_FIRST_PIPE_INSTANCE`，`bInheritHandle = TRUE` 且泄漏 `PSECURITY_DESCRIPTOR`；低完整性沙箱客户端还可发送 `WEASEL_IPC_TRAY_COMMAND` 驱动服务端执行 `ShellExecuteW`。
2. **第三方宿主进程全局状态污染与 `ExitProcess`（P0）**：
   - `include/StringAlgorithm.hpp:18-24, 63-67`：`to_lower()` 在所有加载 `weasel.dll` 的宿主进程内无锁调用 `std::setlocale(LC_ALL, "")` 篡改全局 C Locale；`iequals` 未检查两字符串等长，短目标串导致越界读；
   - `include/WeaselUtility.h:103-112`：`is_wow64()` 失败分支调用 `ExitProcess` 直接终止宿主进程。
3. **服务端生命周期 UAF、锁缺失与持锁模态框死锁（P0/P1）**：
   - `WeaselIPCServer/WeaselServerImpl.cpp:42-195`：栈局部变量 `listener` 被分离线程按引用捕获，服务退出触发 UAF；`OnColorChange`、`OnEndSystemSession` 及托盘菜单回调未加 `g_api_mutex`；`_RefreshTrayIcon` 分离线程锁外读取 `m_ui.style()`；`HighlightCandidateOnCurrentPage` / `ChangePage` 丢弃返回值恒返 `0`；
   - `WeaselServer/WeaselServerApp.cpp:62`：管道线程在持有 `g_api_mutex` 期间弹出模态 `MessageBoxW`，阻塞全系统输入客户端。
4. **IPC 通道、`RimeWithWeasel` 与 `WeaselDeployer` 健壮性缺陷（P0/P1）**：
   - `WeaselIPC/Configurator.cpp:17-21`：误判 `!m_pTarget->p_context` 而解引用空 `p_config`；`Deserializer.cpp:11-28` 无锁初始化 `s_factories`；`PipeServer` 继承客户端 `_Send` 断连时持锁自连死锁、`ConnectNamedPipe` 漏判 `ERROR_PIPE_CONNECTED`、客户端 `_Connect` 无限等待、`ReceiveBuffer` 长度校验偏移错位；
   - `RimeWithWeasel/RimeWithWeasel.cpp`：`style/label_format` 未校验占位符直接传给 `swprintf_s`（`__fastfail` 崩溃）、`m_session_status_map[ipc_id]` 注入 `0` 号幽灵会话、`_GenerateNewWeaselSessionId` 按值拷贝会话表、`StartMaintenance` 在 `Finalize()` 后调 Rime API、`UpdateColorTheme`/`ReloadSkin` 漏判 `m_disabled`、局部 `static char` 跨会话串扰、`RimeStatus` `free_status` 后指针悬垂、`blend_colors` 全透明 `0/0` 除零；
   - `WeaselDeployer/Configurator.cpp:410-419`：`SyncUserData` 失败漏调 `EndMaintenance()`；`DictManagementDialog.cpp:112` 与 `UIStyleSettings.cpp:43` 用 `CP_ACP` 解码 UTF-8 中文路径；`SwitcherSettingsDialog.cpp:164` `new[]` 配标量 `delete` 且泄漏 `RimeSchemaList`。

## 影响范围与处置计划

- 影响 `include/`、`WeaselIPC`、`WeaselIPCServer`、`WeaselServer`、`RimeWithWeasel`、`WeaselDeployer`。
- 统一纳入 [11-ipc-security-and-server-concurrency.md](../pr-plans/11-ipc-security-and-server-concurrency.md)，同步合入上游 `b77f4bd`、`fb2998e`、`31e741c`、`c4c2aaf`。
