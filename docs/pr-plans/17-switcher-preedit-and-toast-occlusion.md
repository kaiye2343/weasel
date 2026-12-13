# PR 17：修复 `Ctrl + \`` 状态面板标题残留与 `Ctrl + T` 开关提示框遮挡

状态：待实施（供执行代理按本计划实现，完成后交由主代理审查与验收）｜优先级：P1｜工作分支：`shorekeeper`

---

## 一、目标与问题背景

本次修复用户真机反馈的两个原生交互问题，**不改 `UIStyle` 序列化协议、不改 `librime` 核心、不触碰用户 `RimeData` / `.userdb`**：

1. **问题 A（`Ctrl + \`` 状态面板标题残留）**：
   - 现象：按 `Ctrl + \`` 呼出万象状态面板（`schema_id == ".default"`，`switcher/caption == "「万象状态面板」"`）后，若用户点击别处、切换窗口，或在浏览器 / Electron 等宿主中触发焦点切换，输入框里经常残留 `「万象状态面板」` 字样。
   - 根因（已对照源码确认）：
     - [RimeWithWeasel.cpp](../../RimeWithWeasel/RimeWithWeasel.cpp) `_Respond()`（约 L1248、L1319）在 `schema_id == ".default"` 时仍将 `switcher/caption` 作为 `ctx.preedit` 且照常发送 `config.inline_preedit=1`；
     - [EditSession.cpp](../../WeaselTSF/EditSession.cpp) `DoEditSession()`（约 L48–L50）未排除 `.default`，直接调用 `_ShowInlinePreeditSync()` 通过 TSF `SetText()` 将 `「万象状态面板」` 真实写入宿主输入框；
     - 当宿主（Chrome / Edge / Electron / VS Code 等）在失焦前先一步提交/终止当前 TSF composition 时，[Composition.cpp](../../WeaselTSF/Composition.cpp) `OnCompositionTerminated()`（约 L587–L590）见 `_status.composing == true` 仅清空 `_pComposition`，随后 `OnKillThreadFocus() -> _AbortComposition()` 已无法清除已上屏文字，导致 `「万象状态面板」` 永久残留在输入框。

2. **问题 B（`Ctrl + T` 等打字中开关提示框被候选窗遮挡）**：
   - 现象：打字过程中（候选窗处于展开状态）按 `Ctrl + T`（以及 `Ctrl + A / S / E / G` 等 `when: has_menu` 开关快捷键），弹出的 `提示开` / `提示关` 小框被当前候选窗挡住。
   - 根因（已对照源码确认）：
     - `WeaselServer.exe` 在 [RimeWithWeasel.cpp](../../RimeWithWeasel/RimeWithWeasel.cpp) `_ShowMessage()`（约 L1142–L1144）调用 `m_ui->Update(ctx, status); m_ui->ShowWithTimeout(m_show_notifications_time);` 弹出 1.2 秒提示框；
     - 几毫秒后目标应用内 `weasel.dll` 的 TSF 候选窗在 [EditSession.cpp](../../WeaselTSF/EditSession.cpp)（约 L55–L67）刷新并重新 `SetWindowPos(HWND_TOPMOST, ...)`；
     - 提示框 `m_candidateCount == 0`，在 [WeaselPanel.cpp](../../WeaselUI/WeaselPanel.cpp) `_RepositionWindow()`（约 L2097、L2120–L2169）中跳过 `PlaceCandidateWindow` 逻辑，默认落到与候选窗相同的光标下方位置 `m_inputPos.bottom`，又未在 `ShowWithTimeout()` 刷新 `m_placement`，最终被面积更大且晚一步置顶的 TSF 候选窗完全盖住。

---

## 二、约束与红线（必须遵守）

1. **遵守根目录 [AGENTS.md](../../AGENTS.md)**：
   - 仅修改本计划涉及的文件；严禁修改或提交工作区已有未提交文件（`tools/SkinFileTrace/README.md` 及 `docs/issues/2026-10-*`、`2026-11-*`）。
   - Commit 信息**不得添加任何 AI / 工具署名或 `Co-authored-by`**。
   - 严禁修改 `%APPDATA%\Rime`、`C:\Users\12877\RimeData` 或 `C:\Program Files\Rime\`；严禁驱动本机桌面窗口/键鼠做交互测试。
   - 修改 C++ 代码遵循 `.clang-format`。
2. **禁止修改 `UIStyle` 序列化布局（`include/WeaselIPCData.h`）**：本次两个问题都不需要改 IPC 序列化结构。
3. **关键 CI 兼容接缝（极易踩坑，严禁破坏）**：
   - [tools/test-native-regressions.ps1](../../tools/test-native-regressions.ps1) 会将历史提交 `549eb69:WeaselPanel.cpp` 与当前 `HEAD` 的 `WeaselPanel.h` + `WeaselUI.cpp` 混合编译：
     - **任何在 `WeaselUI.cpp` 中调用的新 `WeaselPanel` 成员函数或字段，必须在 `WeaselPanel.h` 中 `inline` 定义**（不能只在 `WeaselPanel.cpp` 定义，否则历史 `WeaselPanel.cpp` 链接失败）；
     - 保持 `void WeaselPanel::Refresh()` 签名不变；
     - 保持 `WeaselUI.cpp` 中 `UIImpl::Show()` 的精确语句 `if (!shown) panel.ReloadPlacement();` 原样存在。
   - [tools/test-native-start-time.ps1](../../tools/test-native-start-time.ps1) 依赖 `ServerImpl::Start()..Stop()` 与 `current_time()..#define DEBUG` 结构，本 PR 不应改动这两处。
   - CI 的 `build-diagnostics.json` 门禁要求 **x64 与 Win32 均为 0 生产警告、0 错误**。

---

## 三、实施方案

### 任务 1：彻底禁止状态面板（`schema_id == ".default"`）写入输入框 `inline_preedit`

涉及文件：
- [RimeWithWeasel/RimeWithWeasel.cpp](../../RimeWithWeasel/RimeWithWeasel.cpp)
- [WeaselTSF/EditSession.cpp](../../WeaselTSF/EditSession.cpp)
- [WeaselTSF/Composition.cpp](../../WeaselTSF/Composition.cpp)（如需要抽同步清理辅助函数）
- [WeaselTSF/WeaselTSF.h](../../WeaselTSF/WeaselTSF.h)
- [WeaselUI/StandardLayout.cpp](../../WeaselUI/StandardLayout.cpp)
- 核查并按需适配 [WeaselUI/WeaselPanel.cpp](../../WeaselUI/WeaselPanel.cpp)、[WeaselUI/HorizontalLayout.cpp](../../WeaselUI/HorizontalLayout.cpp)、[WeaselUI/VerticalLayout.cpp](../../WeaselUI/VerticalLayout.cpp)、[WeaselUI/VHorizontalLayout.cpp](../../WeaselUI/VHorizontalLayout.cpp)

具体修改点：

1. **服务端 `_Respond()`（[RimeWithWeasel/RimeWithWeasel.cpp](../../RimeWithWeasel/RimeWithWeasel.cpp) 约 L1175–L1322）**：
   - 在读取 `RimeStatus` 时记录 `bool is_schema_menu = (status.schema_id && std::strcmp(status.schema_id, ".default") == 0);`（注意在 `free_status(&status)` 之前判断）。
   - 输出 `config.inline_preedit=` 时改为：
     ```cpp
     const bool effective_inline_preedit =
         session_status.style.inline_preedit && !is_schema_menu;
     body.append(L"config.inline_preedit=")
         .append(std::to_wstring((int)effective_inline_preedit))
         .append(L"\n");
     ```
   - **重要**：不要修改 `session_status.style.inline_preedit` 本身，确保退出 `.default` 状态面板后立即自动恢复正常 `inline_preedit`。

2. **TSF 前端纵深防御与中途切入清理（[WeaselTSF/EditSession.cpp](../../WeaselTSF/EditSession.cpp) 约 L42–L52）**：
   - 判定：
     ```cpp
     const bool allowInlinePreedit =
         config.inline_preedit && _status.schema_id != L".default";
     ```
   - 当 `_IsComposing() && allowInlinePreedit` 时，照常调用 `_ShowInlinePreeditSync(ec, _pEditSessionContext, context);`。
   - **关键边界（打字中途按 `Ctrl + \``）**：若用户已输入部分拼音（输入框里已有之前插入的内嵌预编辑串 `_hasLastInlinePreedit && !_lastInlinePreedit.empty()`），此时直接按 `Ctrl + \`` 进入 `.default` 面板导致 `allowInlinePreedit` 变为 `false`，须在同一 `DoEditSession(TfEditCookie ec)` 内同步将当前 `_pComposition` 范围内的文本清为空串 `L""`（清除显示属性并 `SetText(ec, 0, L"", 0)`，同时重置 `_hasLastInlinePreedit = false`、`_lastInlinePreedit.clear()`、`_lastInlineCursor = -1`），避免旧拼音在状态面板打开期间挂在输入框里被误提交。

3. **UI 渲染层显示状态面板标题（[WeaselUI/StandardLayout.cpp](../../WeaselUI/StandardLayout.cpp) 约 L382–L385 及关联布局）**：
   - 修改 `StandardLayout::IsInlinePreedit()`：
     ```cpp
     bool StandardLayout::IsInlinePreedit() const {
       return _style.inline_preedit &&
              (_style.client_caps & weasel::INLINE_PREEDIT_CAPABLE) != 0 &&
              _status.schema_id != L".default";
     }
     ```
   - **同步核查**：grep 检查 `WeaselUI/` 内直接判断 `_style.inline_preedit` / `m_style.inline_preedit` 的位置（特别是 `StandardLayout.cpp` L163/L270/L283、`HorizontalLayout.cpp` L184/L234、`VerticalLayout.cpp` L221、`VHorizontalLayout.cpp` L536、`WeaselPanel.cpp` L314/L572/L1231/L1611），确认当 `m_status.schema_id == L".default"` 且 `m_style.inline_preedit == true` 时：
     - 面板顶部能正常渲染 `「万象状态面板」` 标题（`!IsInlinePreedit() && !_context.preedit.str.empty()`）；
     - 候选窗背景、圆角与翻页标记不会因为某处仍读裸 `_style.inline_preedit` 而出现错位或缺圆角。

---

### 任务 2：打字中弹出的状态提示框自动避开候选窗（对侧定位）

涉及文件：
- [WeaselUI/SkinGeometry.h](../../WeaselUI/SkinGeometry.h)
- [WeaselUI/WeaselPanel.h](../../WeaselUI/WeaselPanel.h)
- [WeaselUI/WeaselPanel.cpp](../../WeaselUI/WeaselPanel.cpp)
- [WeaselUI/WeaselUI.cpp](../../WeaselUI/WeaselUI.cpp)
- [RimeWithWeasel/RimeWithWeasel.cpp](../../RimeWithWeasel/RimeWithWeasel.cpp)（只确认 `_ShowMessage` 传入的 `status.composing` 是否真实反映当前打字状态）

具体修改点：

1. **核实 `_ShowMessage()` 时的 `status.composing`（[RimeWithWeasel/RimeWithWeasel.cpp](../../RimeWithWeasel/RimeWithWeasel.cpp) 约 L672–L695、L1093–L1149）**：
   - 在 `_UpdateUI(ipc_id)` 中，先执行 `_GetStatus(weasel_status, ipc_id, weasel_context)`，当处于 TSF 打字状态时 `weasel_status.composing == true`；随后 L692 进入 `else if (!_ShowMessage(weasel_context, weasel_status) && !is_tsf)`，`weasel_status.composing` 已传入 `m_ui->Update(ctx, status)`。
   - 请核实 `weasel_status.composing` 在按下 `Ctrl + T` 时确实为 `true`，且在非打字状态（如空闲切中英 `Shift`、部署提示）为 `false`。

2. **在 [WeaselUI/SkinGeometry.h](../../WeaselUI/SkinGeometry.h) 新增纯几何计算函数 `PlaceNotificationToast()`**：
   - 保持无 Win32 依赖、纯物理像素计算，便于单元测试直接覆盖：
     ```cpp
     // Places a transient notification toast relative to the caret.
     // When candidateActive is true (a TSF candidate panel is currently shown),
     // prefers the opposite vertical side of the caret from the candidate panel
     // to prevent Z-order occlusion, falling back only when screen bounds force it.
     inline CandidateWindowPosition PlaceNotificationToast(
         SkinRect caret, SkinRect work, int width, int height, SkinRect frame,
         const std::vector<SkinRect>& images, int offsetX, int gap,
         int candidatePreference, bool avoidDecorations, bool candidateActive);
     ```
   - 方向规则（注意 `SkinGeometry.h` 约定：`-1`=native, `0`=auto, `1`=below, **`2`=above**）：
     - 当 `candidateActive == false`：保持现有默认行为（优先下方，不足时翻到上方）。
     - 当 `candidateActive == true`：
       - 先判断候选窗会落在光标哪一侧：若 `candidatePreference == 2`（上方），则候选窗在上方；否则若下方空间充足（或原生/下方优先），候选窗在下方（若光标已贴近屏幕底部导致候选窗必然翻到上方，即 `work.bottom - caret.bottom < height && caret.top - work.top > work.bottom - caret.bottom`，则候选窗在上方）。
       - 提示框取**对侧偏好**：候选窗在下方 → 提示框偏好 `2`（上方）；候选窗在上方 → 提示框偏好 `1`（下方）。
       - 复用 `PlaceCandidateWindow(caret, work, width, height, frame, images, offsetX, gap, toastPref, avoidDecorations, 0)` 完成避让装饰、屏幕边界夹紧与极端贴边回退。

3. **在 `WeaselUI.cpp` 与 `WeaselPanel.h / .cpp` 接入对侧定位（严格遵守历史回归接缝）**：
   - 在 [WeaselUI/WeaselPanel.h](../../WeaselUI/WeaselPanel.h) 中以 **inline** 方式新增只读/可写标记（例如 `bool m_is_toast_notification = false;` 及 `inline void SetToastNotification(bool value) { m_is_toast_notification = value; }`），确保 `549eb69:WeaselPanel.cpp` 仍能无报错编译链接。
   - 在 [WeaselUI/WeaselUI.cpp](../../WeaselUI/WeaselUI.cpp)：
     - `UIImpl::ShowWithTimeout()`：调用 `panel.ReloadPlacement();`（加载用户 `display.json` 的 `above`/`below` 偏好）并标记 `panel.SetToastNotification(true);`，在 `ShowWindow(SW_SHOWNA)` 之前或触发定位更新，确保按最新偏好定位；`UIImpl::Hide()`、`UIImpl::OnTimer()`、`UIImpl::Show()` 复位 `panel.SetToastNotification(false);`。
     - **严禁改动** `UIImpl::Show()` 中的 `if (!shown) panel.ReloadPlacement();`。
   - 在 [WeaselUI/WeaselPanel.cpp](../../WeaselUI/WeaselPanel.cpp) `_RepositionWindow()`（约 L2096–L2170）：
     - 检测打字期提示框分支：`(m_is_toast_notification || (!m_ctx.aux.empty() && m_ctx.cinfo.empty() && m_ctx.preedit.empty())) && m_status.composing && m_candidateCount == 0 && !hide_candidates && rcWorkArea.right > rcWorkArea.left && rcWorkArea.bottom > rcWorkArea.top`：
       - 使用 `m_has_caret ? m_caret_rect : m_inputPos` 作为 `caret` 锚点；
       - 调用 `PlaceNotificationToast(..., placementPreference, m_placement.avoid_decorations, true)`；
       - `SetWindowPos(HWND_TOPMOST, placed.x, placed.y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOREDRAW);`
       - **直接 `return;`，严禁修改 `m_inputPos.bottom`！**（防止连续按 `Ctrl + T` 时因 `m_inputPos.bottom` 被覆写导致窗口漂移）。
     - 非打字期提示框（`!m_status.composing`）走原逻辑不变。

---

## 四、测试与验证要求

### 1. 必须补充的自动化测试
1. **在 [tests/skin_geometry_test.cpp](../../tests/skin_geometry_test.cpp) 新增 `PlaceNotificationToast` 单测**：
   - `candidateActive = true` + 候选默认下方（`pref = 0 / 1 / -1`）→ 提示框落在光标上方，且与候选矩形**无交集**；
   - `candidateActive = true` + 候选配置上方（`pref = 2`）→ 提示框落在光标下方，且与候选矩形**无交集**；
   - 光标贴近屏幕上边缘 / 下边缘 → 安全回退并保持在 `workArea` 范围内；
   - 连续调用多次且光标不变 → 坐标完全一致（无漂移）；
   - `candidateActive = false` → 保持原下方优先行为。
2. **新增 `.default` 状态面板 `inline_preedit` 抑制回归测试**（接入 [tools/test-upstream-adaptations.ps1](../../tools/test-upstream-adaptations.ps1) 或新增独立脚本并挂入 [.github/workflows/commit-ci.yml](../../.github/workflows/commit-ci.yml) 的 x64 与 Win32 测试步骤）：
   - 验证 `StandardLayout::IsInlinePreedit()` 在 `schema_id == L".default"` 时返回 `false`，普通方案（如 `L"wanxiang_daily"`）返回 `true`；
   - 验证源码/行为契约：`_Respond()` 对 `.default` 发送 `config.inline_preedit=0` 且不改写 `session_status.style.inline_preedit`；`EditSession.cpp` 对 `.default` 禁止调用 `_ShowInlinePreeditSync` 并在中途切入时清空旧内嵌串。

### 2. 本地与 CI 必跑检查
- 运行 `cl /nologo /EHsc /W4 tests\skin_geometry_test.cpp /Fe:skin_geometry_test.exe` 及新增测试（如本机无 MSVC 可由 GitHub Actions 跑）；
- 推送到 `shorekeeper` 后确认 [.github/workflows/commit-ci.yml](../../.github/workflows/commit-ci.yml) 全套流水线 **100% 绿灯**，尤其检查：
  - `Test skin geometry`
  - `Test upstream response, hover and version adaptations without UI`
  - `Test native timing, IPC bounds and control tree isolation`（x64 + Win32）
  - `Test isolated historical controls`（`549eb69` 混合编译回归）
  - `Enforce native diagnostic baseline`（`0` 错误、`0` 生产警告、`0` 负控制警告）

---

## 五、交付物与验收标准（交由主代理验收）

执行代理完成后，请向用户/主代理汇报：
1. 修改文件清单与 `git diff --stat`（确认未触碰 6 个受保护工作区文件、未改 `WeaselIPCData.h`）；
2. 新增测试清单与运行结果；
3. GitHub Actions CI Run 链接与 `build-diagnostics.json` 零警告确认。

**验收通过标准**：
- [ ] `schema_id == ".default"` 期间服务端发 `config.inline_preedit=0`、TSF 绝不写入宿主输入框、中途切入清旧串、候选窗正常展示 `「万象状态面板」` 标题且圆角/布局完整；
- [ ] 打字中按 `Ctrl + T / A / S / E / G` 弹出的 1.2 秒状态提示框显示在候选窗对侧且无遮挡，连续多次按键不漂移，非打字期提示框行为不变；
- [ ] 全套自动化测试与 CI x64/Win32 打包 100% 通过、0 警告、0 错误；
- [ ] 真机复测（由用户本人执行）：
  1. 在浏览器/编辑器里按 `Ctrl + \`` 后直接用鼠标点别处或切窗口，输入框**不再残留** `「万象状态面板」`；
  2. 打字中途按 `Ctrl + \`` 弹出状态面板，再按 `Esc` 退出，原输入框无脏字残留且后续打字 `inline_preedit` 正常；
  3. 打字展开候选窗时按 `Ctrl + T` / `Ctrl + A`，`提示开 / 提示关` 小框清晰出现在光标另一侧，不被候选窗遮挡。

---

> **可选顺带项（不强绑本次 PR，如顺手可另起小提交）**：
> 覆盖安装时若旧版 `Shorekeeper.Manager.exe` 仍在运行，Windows 文件锁会导致 `SettingsCenter\` 未被覆盖。可在 `output/install.nsi` 写入 `SettingsCenter\` 前增加温和关闭或提示关闭 `Shorekeeper.Manager.exe` 的逻辑（须保证不干扰正常使用及静默升级退出码）。
