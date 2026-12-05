# PR 06：设计器与原生布局及字体对照

状态：已完成（本机 Canvas 对照实测通过并接入 CI 归档）｜优先级：P2｜依赖：无

## 目标

补齐离线网页皮肤设计器（HTML5 Canvas）与小狼毫原生渲染器（DirectWrite）在 96 / 144 / 192 DPI 下的真实字体宽度测量对照报告，并将该只读对照纳入可重复验证流程，明确记录双端排版契约与合理舍入误差边界。

## 本次代码审查发现（浏览器启动失败根因与脚本隐患）

对照 [浏览器启动失败单](../issues/2026-10-30-headless-font-browser-startup.md)、`tools/compare-canvas-font-facts.cjs`、`tests/designer_browser_test.cjs` 与 `.github/workflows/commit-ci.yml:49-54`：

1. **为什么 10-30 本机运行失败而 CI 的 `designer_browser_test.cjs` 成功**：
   - 10-30 运行时显式传入了 `DESIGNER_BROWSER_CHANNEL='msedge'`，且运行在 Codex 桌面版的 **MSIX 包虚拟化沙箱进程树**内（临时目录落于包 `AC/Temp`），系统安装的 `msedge.exe` 启动时尝试跨进程边界 `TransactNamedPipe` 失败（`0x6D`）并立即退出。
   - 反观仓库 `designer/node_modules/playwright` 自带或安装的独立 `chromium`（不设 `DESIGNER_BROWSER_CHANNEL`），在标准非 MSIX 终端及 GitHub Actions `windows-2022` 中已稳定通过 32 项浏览器测试。
2. **`tools/compare-canvas-font-facts.cjs:18,44` 的潜在误判缺陷**：
   - 第 18 行写了 `await context.route("**/*", route => { requests++; return route.abort(); });`，第 44 行写了 `if (requests) throw Error("Unexpected network request...")`。
   - 注意对比 `tests/designer_browser_test.cjs:12`（只拦截或统计 `/^https?:/`）！若浏览器在空白页对非外部协议或 favicon 触发内部路由回调，`requests` 会自增导致测试误抛异常；应仅将 `http:` / `https:`（及任何外部远程 URL）计入违规网络请求并阻断全部外部访问。
3. **字形基线（Glyph Baseline）契约边界**：
   - `WeaselSkinPreview` 当前导出的 `native-text-facts` 给出的是 DirectWrite 布局框矩形 `[left, top, right, bottom]`，并未导出 `DWRITE_LINE_METRICS::baseline`。因此脚本将 `nativeGlyphBaseline` 标为 `unavailable` 是诚实准确的；若需精确验证混合字号（12pt 候选字 + 10pt 旁侧注音）的基线对齐，可在无窗口原生事实导出器中补充 `DWRITE_LINE_METRICS` 的只读 `baselinePx` 字段。

## 实施步骤

1. **修正 `tools/compare-canvas-font-facts.cjs` 的路由统计与启动诊断**：
   - 继续默认阻断一切 `http:` / `https:` / `ws:` / `wss:` 外部请求并计入违规 `requests`；对浏览器启动失败保留明确 stderr 捕获（不强改系统安全策略、不附加用户日常 Edge Profile）。
2. **可选增强：补充原生 DirectWrite 行基线事实**：
   - 检查 `WeaselSkinPreview` 的 `--layout-facts` 输出（及 `tools/native-layout-facts.cjs`），在不影响现有 24/24 断言兼容性的前提下，评估通过 `IDWriteTextLayout::GetLineMetrics` 导出真实 `baselinePx`，使双端不仅能比对文字框宽度，还能核对旁侧注音基线偏移。
3. **在标准非包环境与 CI 生成真实对照报告**：
   - 使用独立 Playwright `chromium`（与 `commit-ci.yml` 一致，安装了 `Microsoft YaHei UI` 的 Windows 环境）输入原生 `--layout-facts` 产出的 JSON，生成 `font-comparison.json`。
   - 将该对照接入 `tools/test-native-layout-facts.ps1` 或 `commit-ci.yml`（作为产物归档与结构契约校验，不设伪造的「0px 宽度误差」硬门槛，因为 DirectWrite ClearType 亚像素悬伸 `overhang` 与 Canvas `measureText` 本就存在 1～3px 的合理物理差异）。
4. **更新 `docs/LAYOUT-FACTS-20261030.md`（或新报告）与设计器提示**：
   - 如实记录 96/144/192 DPI 下的最小/最大像素偏差范围，明确网页设计器用于布局预览与锚点编辑，最终换行/字宽以原生预览为准。

## 涉及文件

- `tools/compare-canvas-font-facts.cjs`、`tools/test-native-layout-facts.ps1`
- （可选基线事实增强）`WeaselSkinPreview/Preview.cpp`、`tools/native-layout-facts.cjs`
- `.github/workflows/commit-ci.yml`、`docs/LAYOUT-FACTS-20261030.md`

## 验收标准

- 在非包隔离环境及 CI Windows runner 上成功生成 `font-comparison.json`，外部网络请求数为 0，覆盖全部样本与三个 DPI（96/144/192）。
- 原有 62 项设计器逻辑测试、32 项浏览器回归与双架构 24/24 原生布局及鼠标命中事实测试全部通过。
- 实事求是报告 DirectWrite 与 Canvas 的测量差异，不宣称逐像素完全等同。

## 实施结果（2026-12-05）

1. 修复 `tools/compare-canvas-font-facts.cjs` 路由拦截（仅允许 `^about:` 内部空白页，阻断并统计一切外部请求），兼容采集 Canvas `fontBoundingBoxAscent` 与原生 `DWRITE_LINE_METRICS::baseline`（`tests/native_layout_facts.h` 新增 `textBaselineOffsetPx` / `commentBaselineOffsetPx`）。
2. 在标准非 MSIX Windows 环境对 `.165` 原生 `native-x64.json` 实测生成 `canvas-font-comparison-20261205.json`：`networkRequests = 0`，96/144/192 DPI 各 20 样本，96 与 144 DPI 宽度偏差 `0 px`，192 DPI 宽度偏差 `[-1, 0] px`（`maxAbsoluteDeltaPx = 1`）。详见 [LAYOUT-FACTS-20261030.md](../LAYOUT-FACTS-20261030.md)。
3. 已将 `compare-canvas-font-facts.cjs` 接入 `tools/test-native-layout-facts.ps1` 自动生成并归档 `output/archives/canvas-native-font-facts-x64.json`。

---

## 历史批次记录（2026-10-30）

[本批报告](../LAYOUT-FACTS-20261030.md)：复用 .165 x64 无窗口事实入口，24 固定布局／24 DirectWrite 事实在本机通过；补充多个 DPI 的尺寸差异和输入／程序摘要。headless Canvas 对照在浏览器启动前失败，已建单并停止该路径；没有真实字体等值、字形 baseline 或桌面交互验收，不将本 PR 全部标完成。
