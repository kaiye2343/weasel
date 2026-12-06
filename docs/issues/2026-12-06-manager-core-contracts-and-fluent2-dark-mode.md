# 托管核心库路径/YAML 契约缺陷、设计器默认值漂移与 Fluent 2 深色模式适配隐患

日期：2026-12-06。状态：全仓代码审查确认，纳入 PR 15 与 PR 16 修复。

## 实际证据

1. **`Shorekeeper.Core` 路径、YAML、词库、短语与同步缺陷（P0/P1）**：
   - `manager/Shorekeeper.Core/RimeProfiles.cs:21-58, 155-158`：根目录带尾随 `\` 时 `StartsWith(Root + Path.DirectorySeparatorChar)` 恒假并泄漏 `.staging-*`；0 字节或纯注释 YAML 触发 `Documents[0]` / `Single()` 未捕获异常；
   - `manager/Shorekeeper.Core/SettingsModules.cs:77-79`：嵌套 `speller: { 'algebra/+': ... }` 保存时丢失自定义规则并产生双写冲突；快捷短语用 `Dictionary<string,string>` 抹除同码多词与权重，空行锁死保存；
   - `manager/Shorekeeper.Core/DictionarySubscriptions.cs`：遇 `*.bak.custom.yaml` 整页崩溃、跨方案共用 `SkipIncompatible`、漏扫 `$WeaselRoot\data` 共享主词典与 `script_translator@name`；
   - `manager/Shorekeeper.Core/WebDavSync.cs:114-129`：识别 `id == localId` 后漏写 `continue` 重复下载本机自身快照；`SyncPage.cs:22` 认证前覆盖保存错误密码；
   - `manager/Shorekeeper.Core/SkinStore.cs`：整目录打包混入 `Thumbs.db` 且未拦截动态 APNG；`tools/pack-skin.ps1:5` 缺 `-Encoding UTF8`。
2. **网页设计器与原生/托管端默认样式及密度漂移（P1）**：
   - `designer/package.js:36` 默认字号/注音位置（`above` vs `beside`）/留白（`8/4` vs `16/12`）与 `SkinModels.cs`、`SkinPackage.cpp` 不一致；`designer/geometry.js:20` 缺少 `density === "skin"`（`inset = 0`）分支；`designer/app.js` 存在大小写文件名冲突、拖拽中撤销报错、`shadowRadius=0` 仍绘 2px 阴影及预览导出竞态。
3. **设置中心启用 `.NET 10` Fluent 2（`ThemeMode="System"`）的适配阻断与并发问题（P0/P1）**：
   - `manager/Shorekeeper.Manager/App.xaml` 与 `ManagerContext.cs` 存在旧版隐式 `ControlTemplate`、硬编码 `#FAFBFC`/`White` 浅色底及 `FindResource` 静态查找，在系统深色模式下会出现白底白字不可见且无法随系统实时切主题；
   - Windows 11 Mica 使窗口背景透明，`--capture-image` 若不补默认主题底色并扣除标题栏非客户区高度，会输出全黑透明图并裁切底栏；
   - `ManagerContext.Run` 未锁顶层导航与部署按钮、`MainWindow.Reload()` 失败残留旧页面引用、`App.xaml.cs` 单实例命名管道单连接无超时、`ScenePage` 绕过 `ChangeReview` 预览。

## 影响范围与处置计划

- 核心库与设计器契约修复纳入 [15-core-contracts-and-designer-alignment.md](../pr-plans/15-core-contracts-and-designer-alignment.md)；
- 设置中心 Fluent 2 主题与交互重构纳入 [16-settings-fluent2-refactor.md](../pr-plans/16-settings-fluent2-refactor.md)。
