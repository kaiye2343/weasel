# 安装器空路径删根风险、管理员拉起服务与 Setup 注册缺陷

日期：2026-12-06。状态：全仓代码审查确认，纳入 PR 10 修复。

## 实际证据

1. **`WeaselRoot` 为空时跳转卸载段误删盘符根目录（P0）**：
   - `output/install.nsi:157-189`：当 `HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\Weasel` 存在但 `HKLM\Software\Rime\Weasel\WeaselRoot`（`$R1`）为空或损坏时，`StrCmp $R1 "" call_uninstaller` 直接跳入卸载段执行 `ExecWait '"$R1\WeaselSetup.exe" /u'`（实际为 `"\WeaselSetup.exe"`）及 `Delete "$R1\*.*"`（实际为 `Delete "\*.*"`，在管理员令牌下删除当前盘根目录全部文件）。
2. **`Run` 键路径未加引号与管理员令牌直接拉起 `WeaselServer.exe`（P0）**：
   - `output/install.nsi:342-358` 与 `WeaselSetup/WeaselSetup.cpp:128-135`：向 `HKLM\...\Run` 写入未加引号的 `C:\Program Files\Rime\weasel-...\WeaselServer.exe`，存在 `C:\Program.exe` 截断劫持风险；同时安装结束与 Setup 配置后在 UAC 提升令牌下直接拉起 `WeaselServer.exe`，导致日常服务以 `TokenElevation=1` 运行，触发历史“问题1”中的 UIPI 隔离与用户资料目录分叉。
3. **升级前 `/quit` 未等待旧服务进程退出**：
   - `output/install.nsi` 发送 `/quit` 后未等待 `WeaselServer.exe` 完成 `Finalize()` 刷盘退出即进入 `SetOverwrite try` 解包，若 `WeaselServer.exe` 或 `rime.dll` 仍被占用会静默跳过覆盖，造成新旧二进制混跑。
4. **`WeaselSetup` 与注册辅助函数缺陷**：
   - `WeaselSetup/imesetup.cpp:308`：`if (ret = ERROR_SUCCESS)` 将比较误写为赋值；
   - `WeaselSetup/imesetup.cpp:381-410`：边正向 `RegEnumKey` 边 `RegDeleteKey` 导致跳过相邻子键，且 `subKey + 4` 无长度校验；
   - `WeaselSetup/imesetup.cpp:157-224`：错误返回分支遗漏 `Wow64RevertWow64FsRedirection`；`:524-527` 忽略 `regsvr32.exe` 退出码恒返 `0`；
   - `include/WeaselUtility.h:208`：`RegGetStringValue` 向 `RegGetValueW` 传入字符数 `MAX_PATH` 而非字节数 `sizeof(szValue)`，导致超 129 字符路径读取失败；
   - `WeaselTSF/Register.cpp:10`：反注册键名误写为 `"Software\\Microsft\\Windows\\CurrentVersion\\Run"`。

## 影响范围与处置计划

- 影响安装/升级（`output/install.nsi`）、输入法注册（`WeaselSetup`、`WeaselTSF/Register.cpp`）及注册表读取辅助函数（`include/WeaselUtility.h`）。
- 统一纳入 [10-installer-and-profile-safety.md](../pr-plans/10-installer-and-profile-safety.md)，同步合入上游 `8696915`、`c3c8727`、`f96ed24` 语言档案顺序保护。
