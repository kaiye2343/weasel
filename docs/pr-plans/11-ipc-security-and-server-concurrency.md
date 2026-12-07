# PR 11：IPC 安全、宿主零污染与服务端/部署器并发加固

状态：已完成代码加固（提交 `53cdfa8`，待 CI 双架构原生测试与实机验收）｜优先级：P0/P1｜关联问题单：[2026-12-06-ipc-concurrency-and-host-isolation.md](../issues/2026-12-06-ipc-concurrency-and-host-isolation.md)

## 目标

收紧命名管道权限边界，消除客户端 DLL 对宿主进程的全局状态污染，修复服务端/IPC/部署器多线程生命周期、死锁与格式化崩溃隐患，并合入上游 `RimeWithWeasel` 锁与去正则提交。

## 实施范围

1. **IPC 管道权限与连接健壮性（`WeaselIPCServer/SecurityAttribute.cpp`、`WeaselIPC/`）**：
   - 收紧管道 SDDL：仅授予当前登录用户与 `ALL_APP_PACKAGES` 管道读写同步权限（去除 `WRITE_DAC`、`WRITE_OWNER`、`FILE_CREATE_PIPE_INSTANCE` 及 `Everyone` 写控权），首实例启用 `FILE_FLAG_FIRST_PIPE_INSTANCE`，设 `bInheritHandle = FALSE`，析构释放 `PSECURITY_DESCRIPTOR`；
   - 在服务端校验调用方令牌完整性级别，拒绝低完整性沙箱客户端执行 `WEASEL_IPC_TRAY_COMMAND` 外部启动动作；
   - 修复 `Configurator.cpp` 判空 `!m_pTarget->p_config`、`Deserializer.cpp` `std::call_once` 线程安全初始化、`PipeServer` 断连不调客户端 `_Reconnect`、`ConnectNamedPipe` 兼容 `ERROR_PIPE_CONNECTED`、客户端 `_Connect` 有界超时与 `ReceiveBuffer` 偏移边界。
2. **宿主零污染（`include/StringAlgorithm.hpp`、`include/WeaselUtility.h`）**：
   - 移除 `to_lower()` 中的全局 `std::setlocale(LC_ALL, "")`，改为无全局副作用的宽字符/ASCII 安全大小写转换；修复 `iequals` 长度相等前置判断；移除 `is_wow64()` 中的 `ExitProcess`。
3. **服务端、`RimeWithWeasel` 与部署器稳定性**：
   - 修复 `WeaselServerImpl.cpp` `listener` 生命周期（成员持有并在退出前同步等待或安全解绑）、为 `OnColorChange`/`OnEndSystemSession`/托盘菜单补齐 `g_api_mutex`、将模态提示移出 `g_api_mutex` 锁外、修复 `HighlightCandidateOnCurrentPage` / `ChangePage` 返回值、修复 `SystemTraySDK` 在 `TaskbarCreated` 后的图标恢复与 `HICON` 生命周期；
   - 合入上游 `b77f4bd`、`fb2998e`、`31e741c`、`c4c2aaf`（`OnNotify` 锁保护与 `_RimeGetColor` 去正则），静态化 `rmspace`，修复 `m_session_status_map` 幽灵键、`_GenerateNewWeaselSessionId` 常引用传参、`StartMaintenance`/`m_disabled` 守卫、局部非 `static` 缓冲、`RimeStatus` 字符串深拷贝、`label_format` 占位符安全校验及 `blend_colors` 零 alpha 守卫；
   - 修复 `WeaselDeployer` `SyncUserData` 异常/失败分支必调 `EndMaintenance()`、UTF-8 中文路径转换与 `SwitcherSettingsDialog` `delete[]` + `free_schema_list`。

## 验收标准

- `tools/test-upstream-ipc.ps1`、`tools/test-native-ipc-bounds.ps1`、`tools/test-native-lifetimes.ps1`、`tools/test-upstream-adaptations.ps1` 与 `tools/test-deployer-cli.ps1` 全部通过，保留 `ResponseSource` 提取锚点不变。
