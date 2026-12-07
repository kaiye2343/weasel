# PR 10：安装器安全加固与上游语言列表保护

状态：已完成代码与契约回归（提交 `aa24dd9`，待 CI 双架构打包与实机验收）｜优先级：P0｜关联问题单：[2026-12-06-installer-uac-and-setup-safety.md](../issues/2026-12-06-installer-uac-and-setup-safety.md)

## 目标

彻底消除安装器空注册表删盘风险、路径未加引号劫持风险与管理员权限拉起日常 `WeaselServer.exe` 隐患，修复 `WeaselSetup` 注册逻辑笔误，并合入上游语言档案顺序保护提交。

## 实施范围

1. **安装脚本加固（`output/install.nsi`）**：
   - 校验旧版 `WeaselRoot`（`$R1`）非空且包含合法目录分隔符与 `WeaselSetup.exe` 后再执行旧版卸载清理，彻底阻断 `Delete "\*.*"`；
   - 为所有 `ExecWait`、`WriteRegStr`（含 `HKLM\...\Run` 与 `UninstallString`）补全双引号路径；
   - 发送 `WeaselServer.exe /quit` 后轮询等待旧进程退出（超时兜底），避免 `SetOverwrite try` 跳过占用中的 `WeaselServer.exe` / `rime.dll`；
   - 安装结束时通过桌面 Explorer 降权令牌（或非提升方式）启动日常 `WeaselServer.exe`，杜绝以 UAC `TokenElevation=1` 管理员令牌常驻运行。
2. **输入法安装与注册修复（`WeaselSetup/`、`include/WeaselUtility.h`、`WeaselTSF/Register.cpp`）**：
   - 修复 `imesetup.cpp` 中 `if (ret = ERROR_SUCCESS)` 赋值笔误、逆序枚举删除注册表子键并校验键名长度、使用 RAII 守卫恢复 `Wow64DisableWow64FsRedirection`、检查 `regsvr32.exe` 退出码；
   - 修复 `WeaselSetup.cpp` 写入 `Run` 键路径双引号与非提升启动；
   - 修复 `include/WeaselUtility.h` `RegGetStringValue` 传入字节大小 `sizeof(szValue)`；
   - 修复 `WeaselTSF/Register.cpp` `"Software\\Microsoft\\Windows\\CurrentVersion\\Run"` 拼写；
   - 合入上游 `8696915`、`c3c8727`、`f96ed24`：安装/升级重注册时保留用户现有语言列表与输入法排序。

## 验收标准

- 静态与契约校验确认 `install.nsi` 无裸路径执行、无空 `$R1` 删除分支、无直接管理员 `Exec "$INSTDIR\WeaselServer.exe"`；
- 新增注册表/路径与语言档案保留逻辑通过双架构（Win32/x64）编译与安装器打包校验。
