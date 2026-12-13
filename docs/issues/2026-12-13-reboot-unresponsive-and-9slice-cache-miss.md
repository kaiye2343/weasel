# 重启/跨会话后输入法完全无反应，及 PR 14 横排 9-Slice 阴影缓存未触发

日期：2026-12-13。状态：本机实证定位完成，进入修复与 CI 回归验证。

## 一、本机实测现场（Windows 10.0.26200.0 / AMD64）

- 已安装版本：`0.17.4.204.f788e1f`（`C:\Program Files\Rime\weasel-0.17.4\`、`C:\Windows\System32\weasel.dll`、`C:\Windows\SysWOW64\weasel.dll` 哈希与时间戳均匹配最新构建，排除旧产物未覆盖）。
- 活动进程：7 个 64 位进程已加载 `C:\Windows\System32\weasel.dll`，TSF 语言配置完整，但 **`WeaselServer.exe` 未运行且 `\\.\pipe\` 无 Weasel 命名管道**。
- 注册表实查：
  - `reg query "HKLM\SOFTWARE\Rime" /reg:64 /s` 返回不存在；
  - `reg query "HKLM\SOFTWARE\Rime" /reg:32 /s` 存在 `WeaselRoot = C:\Program Files\Rime\weasel-0.17.4`。
- 系统事件日志实查：
  - `2026-12-08 18:03:21` Session 1 登录，`18:04:00` 启动 `WeaselServer.exe`（PID 26552）；
  - `2026-12-12 16:17:50` 同用户 `xiaofeng` 登录 Session 3（`TermSrv`），`16:18:22` 启动 PID 33212（产生 `%TEMP%\rime.weasel\rime.weasel.LAPTOP-3KC7A440.xiaofeng.log.INFO.20261212-161822.33212.log`）；`17:21:26` Session 3 注销。
- 渲染日志与激活皮肤实查：
  - 当前皮肤 `shorekeeper 1.0.1 (plush)`（`cornerRadius=12, shadowRadius=6`，3 层装饰均 `z >= 1`），实机 `dpi=144`。
  - `render-3016.log` 显示横排候选窗实际尺寸由 `762x162`（内容区高度 `154~162 px`）逐步增宽至 `1240x276`（`origin=11,122`）。

## 二、根因分析

### 问题 1：重启/跨会话后输入法完全无反应

1. **64 位进程中 `WeaselTSF` 无法读取 `WeaselRoot`，自动拉起服务永远失败**
   - `WeaselTSF/LanguageBar.cpp` 的 `GetWeaselRegName()` 误将 `is_wow64()` 当作“是否为 64 位系统”判断：64 位原生进程中 `is_wow64() == FALSE`，转而查询不存在的 64 位视图 `HKLM\Software\Rime\Weasel`，导致 `_GetRootDir()` 与托盘菜单“重新开始算法服务”在所有 64 位应用中一律失败（`WeaselDeployer/SwitcherSettingsDialog.cpp` 存在同类问题）。
   - `WeaselTSF::_EnsureServerConnected()` 需连错 6 次才尝试拉起，且 `count_server_process()` 未按当前 Windows Session 过滤。
2. **重启登录双启动触发 500ms 互杀竞态**
   - `WeaselServer/WeaselServer.cpp` 注册了 `RegisterApplicationRestart(NULL, 0)`（未设置 `RESTART_NO_REBOOT`），与 `HKLM\...\Run\WeaselServer` 在重启后可能先后拉起两个实例。
   - 后启动实例发 `ShutdownServer()` 后只轮询 `10 × 50ms = 500ms` 即退出；而先启动实例在 `WeaselServerApp::Run()` 中直到析构 `m_server` 才关闭管道，此前需先完成 `m_handler->Finalize()`（刷新 12 个 `.userdb`）与 `win_sparkle_cleanup()`，冷启动极易超过 500ms，导致新旧实例双双退出。
3. **命名管道缺少 Windows Session 隔离**
   - `include/WeaselIPC.h` 的 `GetPipeName()` 为全局 `\\.\pipe\<user>\WeaselNamedPipe`，与 `ServerImpl::Start()` 的会话局部互斥锁不一致。跨会话登录（Session 3）启动的新实例会经全局管道杀掉 Session 1 的 `WeaselServer.exe`，并在 Session 3 注销时退出，留下 Session 1 零服务。
   - 另发现 `WeaselIPCServer/WeaselServerImpl.h` 中 `channel` 声明早于 `sa` 的成员顺序隐患，以及 `OnEndSystemSession` 未区分 `wParam == FALSE`（取消注销）。

### 问题 2：优化未生效且长句输入仍卡顿

1. **PR 14 9-Slice 阴影缓存对横排候选窗 100% 跳过**
   - `WeaselUI/WeaselPanel.cpp` 要求 `fullW >= tplW && fullH >= tplH`。在 `shorekeeper 1.0.1` + `144 DPI` 下，`shadowRadiusPx=9`、`radius=18`、`blurMarginY≈18~27`、`support=29`，`tplH >= 168 px`，大于单行横排候选窗实高 `fullH = 154~162 px`，导致 `allow9Slice` 恒为 `false`，每键变宽仍退回全图 4 遍 `DoGaussianBlur`。横排变宽场景必须支持横向 3-Slice 模板 `(tplW, fullH)`（及竖排 3-Slice `(fullW, tplH)`）。
2. **残余前端/TSF 热路径冗余**
   - `WeaselUI/WeaselUI.cpp`：`UIImpl::Show()` 在 `Update() -> Refresh() -> RedrawWindow()` 后仍因 `needsPaint` 重复绘制第二遍；
   - `WeaselUI/WeaselPanel.cpp`：对无 `z < 0` 底层图的皮肤，每键仍执行两次空的 `below=true` GDI+ `Flush(FlushIntentionSync)`，并在稳定尺寸帧重复创建/销毁 `_LayerUpdate` 的 `DIBSection`；
   - `WeaselTSF/Composition.cpp`：按键抬起（key-up）时未变化的 inline preedit 仍反复调用 `ITfRange::SetText` 与重复发送相同坐标的 `UpdateInputPosition` IPC。
3. **外部核心边界说明**
   - 日常方案 `wanxiang_daily`（14 个 Lua 模块 + `wanxiang-lts-zh-hans` 语法模型）运行在固定预编译 `librime 1.13.1`（`rime.dll`）上，超长不选词拼音在核心 `MakeSentence` 仍有固有耗时（见 `docs/benchmarks/2026-10-18-official-core-comparison.csv`），本次仅修复本仓库可控的前端、TSF、IPC 与服务生命周期问题，不篡改词库或固定 `rime.dll`。

## 三、修复与验证计划

- 修复：Session 隔离命名管道 + LPAC 管道权限 + `Server::Finalize()` 提前关管道 + `RESTART_NO_REBOOT` 与同会话进程退出等待 + 64/32 位双视图 `WeaselRoot` 查询与写入 + TSF 同会话即时冷却拉起；横向/纵向 3-Slice 与 9-Slice 阴影缓存 + 跳过空底层 GDI+ 刷盘 + `_LayerUpdate` 同尺寸表面复用 + 消除 `Show()` 首键双绘 + TSF 未变化 inline preedit / caret IPC 去重。
- 回归验证：新增原生会话/启动/注册表视图测试并接入 `.github/workflows/commit-ci.yml`；扩展 `WeaselSkinPreview --redraw-test` 断言变宽场景 `ShadowSliceHits` 实际命中且像素哈希与无缓存路径逐字节一致；推送 `shorekeeper` 通过原 CI 工作流产出安装包。
