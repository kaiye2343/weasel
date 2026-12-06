# 上游 Weasel 提交对齐记录（截至 `78ca35b`，2026-12-06）

本文档记录 `shorekeeper` 分支相对官方上游 `upstream/master`（截至 `78ca35b`）的逐项合入、适配与有意排除说明。

## 提交处置矩阵

| 上游提交 | 模块 | 主题 | `shorekeeper` 处置方式 |
| --- | --- | --- | --- |
| `8696915` | `WeaselSetup` / `WeaselTSF` | 安装/升级时通过 PowerShell 脚本备份恢复用户语言列表顺序，并将 TSF `hkl` 置为 `NULL` | **已适配整合（PR 10）**：新增 `WeaselSetup/WeaselLanguageProfile.ps1` 与 `tests/TestWeaselLanguageProfile.ps1`，在 `install()` / `uninstall()` 保存与恢复顺序，同时保留 `FindIME` 生命周期测试接缝 |
| `c3c8727` | `WeaselSetup` | 修复升级过程丢失输入法档案 | **已适配整合（PR 10）**：`output/install.nsi` 升级分支不再预先卸载注销 TSF 档案 |
| `f96ed24` | `WeaselTSF/Register.cpp` | 注册更多中文区域档案并修正 `"Microsoft"` 拼写 | **已适配整合（PR 10）** |
| `b77f4bd` | `RimeWithWeasel` | 使用 `m_notifier_mutex` 保护通知队列与会话回调 | **已整合（PR 11）** |
| `fb2998e` / `31e741c` | `RimeWithWeasel` | 零正则重写 `_RimeGetColor` 并加固 `blend_colors` 溢出边界 | **已整合（PR 11）** |
| `c4c2aaf` | `RimeWithWeasel` | `_GenerateNewWeaselSessionId` 改为常引用传参 | **已整合（PR 11）** |
| `0ffd4f1` | `RimeWithWeasel` | 按 `log_level` 门控日志初始化，避免默认刷盘 | **将于 PR 13 整合**（与渲染热路径日志门控统一收口） |
| `d806ebe` | `WeaselUI` | 修复候选词数为 0 时多余减去 `_style.spacing` 及零尺寸窗口 | **已适配整合（PR 12）**：同步至 `HorizontalLayout`、`VerticalLayout`、`VHorizontalLayout` 与 `WeaselPanel::_ResizeWindow` |
| `1c67188` | `WeaselUI` | 防止缩放重入与非正尺寸绘制异常（上游针对 DComp 后端） | **已按 GDI + DirectWrite 架构语义适配（PR 12）**：`WeaselPanel` 默认保留优化后 GDI `UpdateLayeredWindow` 后端（见 `docs/pr-plans/08-renderer-evaluation.md`），不引入上游实验性 `d2d.cpp` / DirectComposition 后端，仅移植 `_ResizeWindow` 重入保护、`DoPaint` 尺寸/异常边界保护 |
| `78af684` | `WeaselUI/StandardLayout.cpp` | `GetPreeditSize` 重置 `_range` 并修复 `substr` 长度计算 | **已整合（PR 12）**，同时同步修复 `WeaselPanel::_DrawPreedit` 与 `_DrawPreeditBack` |
| `5070ef5` | `WeaselUI/VHorizontalLayout.cpp` | 竖排分列圆角判断补齐 `i > 0` 与 `i + 1 < candidates_count` 边界检查 | **已整合（PR 12）** |
| `4210a7a` | `WeaselUI/WeaselPanel.cpp` | 候选清空或光标大幅纵向跳变时重置 `m_sticky` | **已适配整合（PR 12）** |
| `78ca35b` 及构建脚本琐碎变更 | CI / 文档 | 上游特定发布流水线调整 | **有意排除**：`shorekeeper` 使用自有离线自包含设置中心、皮肤设计器与回归门禁工作流（`.github/workflows/commit-ci.yml`） |
