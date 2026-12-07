# 问题单：CI `Test dictionary CLI` 编译失败及同源源码抽取缝隙回归

- **创建日期**：2026-12-07
- **发现阶段**：推送 `shorekeeper` 分支（`5d2d897..854fdb1`）触发 GitHub Actions `Rime Weasel build` 双架构 CI
- **初发 CI Run**：`47821424540`（失败，耗时 4m59s）
- **后续 CI Runs**：
  - `47824183349`（`ccf7db3`，通过全部源码抽取/契约回归，暴露 `SwitcherSettingsDialog.cpp` 与 `Layout.cpp` 编译错误）
  - `47826162145`（`32492c3`，除 `WeaselTSF` 1 处成员可见性外其余全仓 0 警告通过）
  - `47828482638`（`f788e1f`，**全部步骤通过**，耗时 13m34s，产物 `shorekeeper-weasel-f788e1fa8db559331523c0d9ec1a8e839e465d14`）
- **当前状态**：**已修复并经双架构 CI 全量验证通过**

---

## 一、实际证据与根因链

### 1. 源码抽取缝隙回归（Run `47821424540`）

- **CI 失败点**：`Test dictionary CLI with isolated Rime and maintenance failures`（`tools/test-deployer-cli.ps1`）
  - `console_setup_under_test.inc(13): error C3861: 'LoadWeaselLogLevelFromRegistry': identifier not found`
  - 根因：提交 `69bed6b` 在 `WeaselDeployer/WeaselDeployer.cpp` 的 `if (IsDictionaryCli...)` 与 `HINSTANCE hInstance` 之间插入 `LoadWeaselLogLevelFromRegistry();`，落入 `tools/test-deployer-cli.ps1` 第 29 行的源码抽取窗口。
- **同源次生风险（提前发现）**：`tools/test-native-start-time.ps1` 第 16 行从 `include/WeaselUtility.h` 抽取 `'inline std::string current_time()'` 至 `'#define DEBUG'`；提交 `69bed6b` 在第 371 行新增的前向声明导致 `class DebugStream` 被一并带入纯标准库夹具。

### 2. 双架构全仓 MSVC 编译暴露项（Run `47824183349` & `47826162145`）

1. `WeaselDeployer/SwitcherSettingsDialog.cpp`：`RimeLeversApi`（`librime 1.13.1` `rime_levers_api.h`）释放列表的成员名为 `schema_list_destroy` 而非 `free_schema_list`；同时先清空列表并重置 `loaded_` 再释放旧 `available_`，避免 `DeleteAllItems()` 期间引用悬空 `ItemData`。
2. `WeaselUI/Layout.cpp(17)`：`MAX_CANDIDATES_COUNT` 原仅声明于 `WeaselUI/StandardLayout.h`，`Layout.cpp` 仅包含 `Layout.h` 导致未声明标识符。
3. `WeaselTSF/Composition.cpp(27)`：`CStartCompositionEditSession::DoEditSession` 调用了声明在 `private:` 下的 `WeaselTSF::_StartCompositionSync`。

---

## 二、修复提交记录

| Commit | 内容 |
| --- | --- |
| `ccf7db3` | `fix(diagnostics): preserve deployer console and current_time test seams` — 将 `LoadWeaselLogLevelFromRegistry()` 移至 `HINSTANCE hInstance` 之后；移除 `current_time()` 前向声明并将 `DebugStream(file, line)` 定义移至 `#define DEBUG` 之后。 |
| `32492c3` | `fix(deployer,ui): use schema_list_destroy and expose MAX_CANDIDATES_COUNT in Layout.h` — 改用 `api_->schema_list_destroy` 并先清空列表再释放旧 `available_`；将 `MAX_CANDIDATES_COUNT` 移入 `WeaselUI/Layout.h`。 |
| `f788e1f` | `fix(tsf): expose sync composition helpers for edit-session classes` — 将 `_StartCompositionSync`、`_EndCompositionSync`、`_ShowInlinePreeditSync`、`_InsertTextSync` 移至 `WeaselTSF` 的 `public:` 组合区段。 |

---

## 三、最终验证结果

- **GitHub Actions Run**：`47828482638`（https://github.com/kaiye2343/weasel/actions/runs/47828482638）
- **结果**：`success`（13m34s，x64 + Win32 双架构全仓编译、全部原生与托管回归、历史负控对照、PDB 符号记录验证、诊断警告基线门禁、原生预览/性能/布局测试及 NSIS 安装包打包全部通过）
- **上传产物**：`shorekeeper-weasel-f788e1fa8db559331523c0d9ec1a8e839e465d14`
