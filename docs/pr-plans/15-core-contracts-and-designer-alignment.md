# PR 15：托管核心库（`Shorekeeper.Core`）与离线网页设计器（`designer/`）契约对齐

状态：已完成（提交 `efdf5ba`，234 项托管测试、64 项设计器逻辑测试与 32 项无头浏览器回归全绿）｜优先级：P0/P1｜关联问题单：[2026-12-06-manager-core-contracts-and-fluent2-dark-mode.md](../issues/2026-12-06-manager-core-contracts-and-fluent2-dark-mode.md)

## 目标

修复 `Shorekeeper.Core` 尾随斜杠路径越界误判、空 YAML 崩溃、嵌套补丁双写、词库订阅/快捷短语/WebDAV 同步/皮肤打包边界缺陷，并对齐网页设计器与原生/托管端的默认样式和密度几何契约。

## 实施范围

1. **路径、YAML 与设置模块健壮性（`manager/Shorekeeper.Core/`）**：
   - 统一使用 `Path.TrimEndingDirectorySeparator` 归一化根目录路径并确保异常时清理 `.staging-*`；
   - 安全处理 0 字节与纯注释 YAML 文档；统一嵌套映射与扁平路径补丁读写（修复 `speller/algebra/+` 规则保留）；
   - 增强快捷短语模块支持忽略空行/注释并保留同码多词与权重条目。
2. **词库订阅、WebDAV 同步与皮肤包契约（`manager/Shorekeeper.Core/`、`tools/pack-skin.ps1`）**：
   - `DictionarySubscriptions` 仅扫描合法 `<schema>.custom.yaml`（忽略 `*.bak.custom.yaml`）、按方案独立维护兼容跳过状态、支持共享数据目录主词典与 `script_translator@name`；
   - `WebDavSync` 在 `id == localId` 时跳过重复下载本机自身快照；认证通过后再持久化同步凭据；
   - `SkinStore.Export` 仅按 `manifest.json` 声明资产精确打包并拦截多帧动态 APNG；`tools/pack-skin.ps1` 显式指定 `-Encoding UTF8`。
3. **离线网页设计器对齐（`designer/`）**：
   - 对齐 `designer/package.js` 默认字号、注音位置（`beside`）与留白（`16/12`）至 `SkinModels.cs` / `SkinPackage.cpp`；
   - 在 `designer/geometry.js` 补齐 `density === "skin"`（`inset = 0`）分支；
   - 修复 `designer/app.js` 大小写文件名冲突、拖拽中按 `Ctrl+Z` 报错、`shadowRadius === 0` 残余阴影及导出预览图离屏画布隔离。

## 验收标准

- `Shorekeeper.Tests`、`designer_test.cjs`、`shorekeeper_compact_test.cjs`、`shared_skin_anchor_fixture_test.cjs` 与 `designer_browser_test.cjs` 全部通过。
