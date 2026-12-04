# PR 09：候选窗装饰避让与跨视图定位修复

状态：已完成代码与几何／诊断契约验证（待 CI 双架构编译与用户实机验收）｜优先级：P0/P1｜依赖：PR 01 版本基线核对

## 背景与代码审查发现

`.183`（`d20cfe2` / `dae2c79`）虽已实现「有图片装饰时默认 `auto`、无装饰时保持 `native`」，但用户实机启用 `shorekeeper 1.0.1/plush` 后仍出现**候选框上翻后底部艺术字压住正在输入的文字**（见 [遮挡问题单](../issues/2026-11-03-183-wordmark-occlusion.md)）。经本次源码审查，定位链路存在三处明确缺口：

1. **窄锚点 + 水平相交过滤导致右移装饰 100% 漏检**：
   - `WeaselTSF/Composition.cpp:176` 将组合范围 `Collapse(ec, TF_ANCHOR_START)` 后再调用 `GetTextExt`，传入 `UpdateInputPosition` 的是零宽/单起点矩形（`rc.left == rc.right`）；`WeaselIME/WeaselIME.cpp:566` 则硬编码 `width = 6`。
   - `WeaselUI/SkinGeometry.h:60-71` 在未触碰屏幕右边界且 `offsetX == 0` 时得到 `x = caret.left - frame.left`，随后仅把满足 `x + image.left < max(caret.right, caret.left + 1)` 的图片计入 `top`/`bottom`。
   - 对 `skins/shorekeeper/manifest.json:58` 的底部艺术字（`anchor: "bottom_left", x: 4, y: -12, width: 160, height: 38`），其屏幕左界为 `caret.left + DPI_SCALE(4) > caret.left + 1`，在窄锚点下**恒被排除在避让边界之外**，上翻时 `bottom` 仅取 `frame.bottom` 而忽略艺术字向下突出的 26 DIP，直接压住组合串右侧文字。
2. **服务端绘制路径的 IPC 位置压缩丢失宽度与超大坐标**：
   - `WeaselIPC/WeaselClientImpl.cpp:124-132` 将 `RECT` 压入 32 位 `DWORD`（1 位 `hi_res`、7 位 `height`、12 位 `top`、12 位 `left`），**完全丢弃 `rc.right`**，且物理坐标超出 `[-4096, 4094]`（多屏 4K 高分屏常见）会被截断。若会话落入 `WeaselServer` 服务端绘制路径，即便前端取得完整组合矩形，服务端也拿不到水平宽度。
3. **包虚拟化／AppContainer 视图下的 `display.json` 读取与重载时序缺口**：
   - `CandidatePlacement` 未进入 `UIStyle` IPC（`include/WeaselSkin.h:7`），客户端 `WeaselPanel::ReloadPlacement()`（`WeaselPanel.cpp:1834`）直接读取 `%LOCALAPPDATA%\ShorekeeperWeasel\display.json`。在 MSIX/包虚拟化宿主（如 Codex 桌面版 `LocalCache`）可能读不到用户目录中的 `display.json`，在低完整性 AppContainer（如系统搜索框）则无读取权限。
   - `WeaselUI/WeaselUI.cpp:43` 仅在 `if (!shown)` 时调用 `ReloadPlacement()`：一方面首次 `UI::Update() -> Refresh() -> _RepositionWindow()` 早于首次 `Show()` 的 `ReloadPlacement()`；另一方面候选窗持续显示期间外部触发 `skin-reload` 不会重载已显示客户端的 `m_placement`。

## 实施步骤

### 阶段 1：建立生产纯几何失败回归与宿主范围核查

1. 在 `tests/skin_geometry_test.cpp` 新增零宽锚点（`caret.left == caret.right`）、IMM 6px 窄锚点与右移底部艺术字（`x = 4`）、居中/右侧顶底装饰在 `auto`/`above`/`below` 及 96/144/192 DPI 下的回归用例，先固定当前行为边界与新契约断言。
2. 保留宽锚点（`caret.right > caret.left + ...`）下右侧立绘不误触发上下推远的既有断言（`tests/skin_geometry_test.cpp:58-61`），防止简单删除水平过滤导致右侧大立绘把候选框推离输入行过远。
3. 在 TSF 编辑会话（`WeaselTSF/Composition.cpp:159-210`）核查同时获取「起点锚点 `rcStart`（负责左对齐）」与「未折叠组合范围 `rcComposition`（负责避让水平跨度）」的可行性，处理 `fClipped`、跨行折行（`rcComposition.bottom > rcStart.bottom + lineTolerance` 时退回单行保守策略）与空组合回退。

### 阶段 2：避让策略定型（需用户在两类边界策略中确认其一或组合）

- **策略 A（双矩形契约 + 窄锚点文字框投影兜底，推荐）**：
  - `PlaceCandidateWindow` 接收对齐锚点 `anchor` 与可选水平占用范围 `inkSpan`（当宿主提供有效单行未折叠组合范围时使用 `inkSpan`；当宿主仅提供窄锚点 `span <= DPI_SCALE(8)` 时，默认至少将与**候选文字框水平范围 `[frame.left, frame.right]`** 重叠的上下边缘装饰纳入 `top/bottom`，而仍排除完全位于文字框右侧外悬区域的纯侧边立绘，或以实际候选框左起合理输入跨度兜底）。
- **策略 B（窄锚点全装饰保守避让）**：
  - 当锚点宽度不足以代表组合串时，所有突出于 `frame.top`/`frame.bottom` 之外的装饰统一参与上下避让。实现最简单，但若皮肤右侧立绘高于文字框顶部，向下弹出时会整体多下移一段距离。

### 阶段 3：补齐跨视图定位偏好与首次显示时序

1. 评估将已解析的 `CandidatePlacement`（4 个标量：`offset_x`、`gap`、`preference`、`avoid_decorations`）纳入服务端的皮肤发布快照或 `UIStyle` 序列化：
   - 若纳入 `UIStyle` IPC：严格遵守 `AGENTS.md`，成套构建 `WeaselTSF`、`WeaselIME`、`WeaselServer`、`WeaselDeployer` 与测试工具，解决 AppContainer / MSIX 虚拟化视图读不到用户 `display.json` 的问题，并在 `WEASEL_IPC_RELOAD_SKIN` 时即时同步到所有客户端。
   - 若暂不改动 `UIStyle` IPC：则必须通过 `SkinAssetPublisher` 同级的公共只读发布文件导出脱敏后的定位参数，并在 `UIImpl::Refresh()` 样式变更时同步触发 `ReloadPlacement()`。
2. 修正 `WeaselUI.cpp` 初次 `Create`/`Update`/`Show` 顺序，确保首次 `_RepositionWindow()` 前已完成 `m_placement` 加载，消除首帧位置跳变。
3. 若需支持服务端 UI 路径的宽范围避让，评估扩展定位消息或在窄锚点兜底策略下验证服务端路径一致性。

## 涉及文件

- `WeaselUI/SkinGeometry.h`、`WeaselUI/WeaselPanel.h`、`WeaselUI/WeaselPanel.cpp`、`WeaselUI/WeaselUI.cpp`
- `WeaselTSF/Composition.cpp`、`WeaselTSF/WeaselTSF.h`、`WeaselIME/WeaselIME.cpp`
- （若走 IPC 同步定位参数）`include/WeaselIPCData.h`、`WeaselIPC/Styler.cpp`、`RimeWithWeasel/RimeWithWeasel.cpp`
- `tests/skin_geometry_test.cpp`、`WeaselSkinPreview/Preview.cpp`

## 验证与退出门槛

- `skin_geometry_test.exe` 通过：覆盖零宽锚点 + `shorekeeper` 艺术字不重叠、宽锚点右侧立绘不过度推远、屏幕上下边缘自动翻转、`constrained` 标记、显式 `native` 及无装饰皮肤原版行为不变、96/144/192 DPI 比例一致。
- `WeaselSkinPreview.exe --placement-test` 与 `commit-ci.yml` 全套双架构（x64/Win32）构建、0 警告诊断门槛及符号校验通过。
- 若修改了 `UIStyle` 序列化，验证新旧成套组件清单及 `test-upstream-ipc.ps1` / `test-upstream-adaptations.ps1`。
- 交付清晰取舍说明；实机安装与桌面输入框（Codex、记事本、浏览器、Windows 搜索框）验收由用户本人执行并单独记录。
