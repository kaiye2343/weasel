# PR 04：词库兼容性验证与方案设计

状态：已完成隔离实测与架构方案落盘｜优先级：P1｜依赖：无

## 目标

在完全隔离的资料目录中，完成预设扩展词库（如 `suiginko/moetype` 带声调／无声调版本）与完整目标万象拼音方案（`amzxyz/rime-wanxiang` 基础版及常见辅助码分支）的真实兼容性核验，同时审视 `DictionarySubscriptions` 现有校验与管理逻辑的边界缺陷，输出经证据支撑、供用户拍板的适配方案。

## 本次代码审查发现（`manager/Shorekeeper.Core/DictionarySubscriptions.cs`）

除既有 [萌娘与万象编码差异单](../issues/2026-10-25-moetype-wanxiang-code-compatibility.md) 记录的 52 种音节差异外，源码审查发现以下需要一并纳入 PR 04/05 的具体问题：

1. **真实缺陷——移除订阅时的词典名前缀碰撞（`:175`）**：
   - `PreviewRemove` 使用 `File.ReadAllText(...).Contains(subscription.DictionaryName, StringComparison.Ordinal)` 检查是否仍被其他 `.yaml` 引用。
   - 预设目录中第一个词库标识为 `moe`（`DictionaryName = "sub_moe"`），第二个为 `moe_plain`（`DictionaryName = "sub_moe_plain"`）。由于 `"sub_moe_plain".Contains("sub_moe") == true`，**一旦用户在任一方案启用了无声调版 `moe_plain`，`PreviewRemove("moe")` 就会误判 `sub_moe` 仍被引用而永久拒绝删除带声调版 `moe`**！必须改为解析 YAML 节点或按完整词典 token 边界匹配。
2. **翻译器实例名匹配过严（`:224`）**：
   - `RequireCompatible` 要求 `engine/translators` 包含精确等于 `"script_translator"` 的标量；而 Rime 方案常使用 `"script_translator@main"` 等命名实例写法，现有判断会误拒合法方案。
3. **纯字面音节集合比对未覆盖拼写代数与辅助码结构（`:228-258`）**：
   - `RequireCompatible` 仅逐行扫描主词典及 `import_tables` 的 `code` 列字面值：
     - 未区分「目标方案是带声调字表（如万象带调基础字表）但扩展词库夹杂少量无声调拼音（`bao`、`shou`）或罕见带调音节（`rōng`）」与「目标万象启用了自然码/鹤形等辅助码（词典编码形如 `ni;nh`），纯拼音词库通过 `speller/algebra` 能否在真实 `librime` 部署中正常编译进 prism 并被检索」。
4. **词库表头列与编码字符集限制（`:293, 306`）**：
   - `DictionaryText.Parse` 拒绝含 `stem` 列的四列 Rime 词典，且音节字符仅允许 `LetterOrDigit` 与 `; _ '`；需核实常见社区开源词库是否存在合法连字符或其他列定义。

## 实施步骤

1. **构建隔离全量验证夹具（只读，不触碰日常 `RimeData`）**：
   - 在 `.tools/dict-compat-eval/`（全新子目录）放入固定版本与记录 SHA256 的目标万象完整源码（含 `wanxiang.schema.yaml`、主词典及全部 `import_tables` 如 `zi`、`jichu`、`lianxiang` 等）与固定版本的 `moe.dict.yaml` / `toneless_moe.dict.yaml`。
2. **分类统计全部不匹配项**：
   - 编写离线分析脚本，输出完整差异报告：总词条数、匹配词条数、缺失音节种类数、涉及词条数，并按成因归类：
     - A 类：带调词库中漏标声调的纯字母音节（如 `bao`、`bing`、`shou`、`ren`）；
     - B 类：现代汉语规范词典外或异读带调音节（如 `rōng`）；
     - C 类：辅助码缺失或格式差异（`code` vs `code;aux`）。
3. **真实 `librime` 隔离部署与检索实测**：
   - 使用固定 `rime.dll` / `WeaselDeployer` 在隔离目录实测：当存在上述 A/B/C 类词条时，官方 `script_translator` 编译 `.table.bin` / `.prism.bin` 是否报错、被拒词条是仅单条不可打出还是拖垮整表编译、无辅助码词条挂载到万象方案后能否通过全拼/双拼正常检索出候选。
4. **形成候选处理方案供用户确认（进入 PR 05 前的门禁）**：
   - **方案 1（严格只读兼容 + 审阅跳过不兼容行）**：保留原下载缓存不变，生成挂载文件 `sub_<id>.dict.yaml` 时将无法通过目标方案音节表校验的词条单独列出（数量、示例、原因），经用户在变更预览中明确确认后跳过不兼容词条写入挂载副本，绝不猜读音。
   - **方案 2（优先接入社区维护的万象专用适配源 + 方案 1 兜底）**：核查是否有开源、许可证清晰且持续维护的万象格式萌娘词库预设源，同时保留方案 1 的「审阅后跳过少量异常音节」能力。
   - **方案 3（维持现状全量拒绝）**：仅优化错误提示，交外部工具转换后再本地导入。

## 验收标准

- 产出可复核的兼容性报告（含输入文件版本、SHA256、分类统计表、真实 `librime` 编译与检索结果）。
- 明确给出各方案在多音字准确性、后续订阅更新自动重算、版本回退及冲突保护上的表现，交用户选定后解锁 PR 05。
- 全程不修改日常配置，不接触 `.userdb` 学习数据库。

## 实施结果（2026-12-05）

- 已基于公开隔离样本 `moe.dict.yaml`（204,330 条）与万象 `dicts/zi.dict.yaml`（51,050 条 / 1,456 种音节）及固定 x64 `librime 1.13.1`（`entry_collector.cc:199` 行为验证）完成全量统计与真实部署检索测试，详见 [DICTIONARY-COMPATIBILITY-20261205.md](../DICTIONARY-COMPATIBILITY-20261205.md)：
  - `moe.dict.yaml` 对 `zi.dict.yaml` 兼容率为 **99.614%**（203,541 条兼容，789 条涉及 51 种轻声后缀与 1 种罕见带调音节 `rōng`）；
  - 辅助码主词典（`code;aux`）因 `packs` 编译按主词典字面 `Syllabary` 匹配，纯拼音词条会被 100% 丢弃，必须继续硬性拦截；
  - 采用方案 1（保留原始缓存不变、默认严格校验、`>= 90%` 高兼容词库支持经用户审阅确认后过滤跳过少量缺失音节词条并通过 `InstalledHash` 维持 `RequireOwned` / 更新 / 回退闭环），已同步由 PR 05 落地。
