# PR 05：词库兼容性与订阅健壮性实现

状态：已完成｜优先级：P1｜依赖：PR 04（已同步落地）

## 目标

1. 按 PR 04 经用户确认的编码兼容方案，实现安全、可追溯、可升级重算与可回退的词库挂载流程。
2. 修复本次代码审查在 `DictionarySubscriptions.cs` 中确认的词典名前缀误判与方案解析边界缺陷。

## 实施范围与具体改动点

### 1. 必做健壮性修复（已由源码确认，无产品歧义）

1. **修复 `PreviewRemove` 词典名前缀碰撞（`DictionarySubscriptions.cs:175`）**：
   - 将粗暴的 `File.ReadAllText(...).Contains(subscription.DictionaryName)` 替换为基于 YAML 结构（检查 `translator/packs`、`translator/packs/+`、`translator/dictionary`、`import_tables` 等标量精确匹配 `== subscription.DictionaryName`）加非解析 YAML 的非标识符边界正则 `(^|[^a-z0-9_])sub_<id>($|[^a-z0-9_])` 双重保护，解决启用 `sub_moe_plain` 后无法删除 `sub_moe` 的 bug。
2. **支持带实例后缀的 `script_translator` 检查（`DictionarySubscriptions.cs:223-227`）**：
   - 识别翻译器声明为 `"script_translator"` 或 `"script_translator@*"` 的方案，给出准确支持或明确提示而不误报格式错误。
3. **根据 PR 04 实测决定是否放宽 `stem` 列只读解析（`DictionarySubscriptions.cs:290-295`）**：
   - 若主流 Rime 词库含 `stem` 列，解析时安全处理而不再整包拒绝。

### 2. 编码兼容适配实现（严格按 PR 04 确认方案执行）

- **原始缓存不可变原则**：`dictionary-subscriptions/<id>/<sha256>.dict.yaml` 始终原样保存上游字节与 SHA256，绝不原地篡改下载源。
- **挂载渲染可复现**：若采用「审阅后跳过不兼容词条」或「确定性规则适配」，在 `PreviewEnable` / `PreviewImport`（更新已启用词库）/ `PreviewRollback` 时：
  1. 在变更预览对话框（`ChangeReview`）明确展示：总词条数、有效挂载数、因音节不兼容跳过/转换的词条数及前 N 条样本、适配规则版本；
  2. 记录已安装 `sub_<id>.dict.yaml` 的期望渲染摘要，使 `RequireOwned`（`:149-153`）在已适配挂载文件上依然能准确区分「管理器生成的合法挂载文件」与「用户手动编辑过的文件」，防止更新覆盖个人补词。
- **禁止红线**：严禁对多音字或未知无声调角色名按单字默认读音猜测补调；严禁静默丢弃词条而不向用户提示；保存与部署继续分开。

## 涉及文件

- `manager/Shorekeeper.Core/DictionarySubscriptions.cs`
- `manager/Shorekeeper.Manager/DictionarySubscriptionPage.cs`、`manager/Shorekeeper.Manager/ChangeReview.cs`（如需展示兼容摘要）
- `manager/Shorekeeper.Tests/DictionarySubscriptionTests.cs`、`docs/DICTIONARY-SUBSCRIPTIONS.md`

## 验证与退出门槛

- `Shorekeeper.Tests` 新增并跑通以下隔离单测：
  1. 同时存在 `moe` 与 `moe_plain` 且启用 `moe_plain` 时，可正常移除未被引用的 `moe`，而移除被引用的 `moe_plain` 仍被正确拦截；
  2. 多音字、特殊角色名、带调/无调混杂、辅助码差异词条在启用预览、更新重算、版本回退、手动修改冲突拒绝（`RequireOwned`）下的完整行为；
  3. 隔离 Rime 部署测试（`test-deployer-cli.ps1` 或专用夹具）确认生成的 `sub_<id>.dict.yaml` 编译 0 错误且可检索目标词条。
- 自动回归与用户实机验收分别记录。

## 实施结果（2026-12-05）

1. **健壮性缺陷修复（`DictionarySubscriptions.cs`）**：
   - `PreviewRemove` 改用非注释行完整标识符边界匹配（`MentionsDictionary`），并对 `.dict.yaml` 仅扫描 `...` 前 YAML 表头，彻底消除 `sub_moe_plain` 误拦 `sub_moe` 移除的前缀碰撞缺陷；
   - `CollectAllowedSyllables` 支持 `script_translator` 与 `script_translator@*` 命名实例；
   - `DictionaryText.Parse` 支持四列 `[text, code, weight, stem]` 只读解析及连字符 `-` 音节字符。
2. **高兼容度审阅跳过与所有权追踪（`DictionarySubscriptions.cs`、`DictionarySubscriptionPage.cs`）**：
   - 新增 `AnalyzeCompatibility` 返回 `DictionaryCompatibilityReport`（总词条、兼容数、不兼容数、按频次排序的缺失音节与前 10 条样本）；
   - 默认 `PreviewEnable` 维持 100% 严格拒绝；当兼容率 `>= 90%`（`CanSkipIncompatible`）且经用户明确确认（`allowSkipIncompatible: true`）时，`RenderFiltered` 在不修改源缓存、不猜读音的前提下跳过不兼容词条，写入审计注释，并通过 `SkipIncompatible` + `InstalledHash` 保证后续 `RequireOwned` 手动编辑保护、`PreviewImport` 更新重算与 `PreviewRollback` 版本回退闭环一致；`< 90%` 兼容（如带调/无调选反或辅助码缺失）继续硬性拒绝。
