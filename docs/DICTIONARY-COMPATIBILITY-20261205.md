# 扩展词库与万象方案编码兼容性实测报告（2026-12-05）

## 1. 测试范围与隔离声明

本报告对应 [PR 04](pr-plans/04-dictionary-compatibility.md) 与 [PR 05](pr-plans/05-dictionary-implementation.md)，全程在仓库内隔离沙箱执行，**未读取或修改 `%APPDATA%\Rime`、日常 `RimeData`、活动 `.userdb` 学习数据库或已安装程序目录**。

核验对象与固定摘要：

| 资产 | 来源与版本 | 规模 | SHA256 |
|---|---|---:|---|
| `moe.dict.yaml` | `suiginko/moetype` 带声调词库（`0.3.7` 隔离样本） | 8,078,186 B / 204,330 词条 | `62D337CF0B743ECB58316F2F1EDA3AC7579AED42870740A36792A38713572DB4` |
| `dicts/zi.dict.yaml` | `amzxyz/rime-wanxiang` 标准版字表（`LTS`） | 51,050 字条 / 1,456 种音节 | `7D2399AA659520DD4E1BD54E8DADCED277AC25E342CCC9CA92714DF0CB242A11` |
| `rime.dll` | 仓库固定 x64 `librime 1.13.1` 构件 | 3,489,792 B | `2D8F1BC3737635A11D9FB1BFCA4DC9E70533633930A8A0142A81CA879C39C45B` |

---

## 2. 全量音节差异统计与成因分类

将 `moe.dict.yaml` 全部 **204,330** 条有效词条逐条比对万象标准版 `dicts/zi.dict.yaml` 的 1,456 种音节：

- **完全匹配词条**：**203,541 条（99.614%）**
- **存在缺失音节的词条**：**789 条（0.386%）**，共涉及 **52 种**未出现在单字表 `zi.dict.yaml` 中的音节。

按成因分为三类：

| 类别 | 音节种数 | 涉及词条数 | 典型样本 | 成因说明 |
|---|---:|---:|---|---|
| **A 类：轻声无调后缀音节** | 51 | 787 | `huan`（189）、`mei`（102，`奥特曼妹妹` `mèi mei`）、`ge`（78，`这个` `zhè ge`）、`xi`（52，`关系` `guān xi`）、`er`（45，`哪儿` `nǎ er`）、`he`（40，`薄荷` `bò he`）、`niang`（31，`姑娘` `gū niang`）、`wei`（18，`刺猬` `cì wei`） | `zi.dict.yaml` 仅对 `a/ba/de/le/ma/me/na/ne` 等语气助词收录无调轻声，而汉语双音节词尾轻声可能仅出现在基础词库或口语词条中 |
| **B 类：罕见/异读带调音节** | 1 | 2 | `rōng`（2） | 字表未收录该声调组合 |
| **C 类：辅助码结构差异（Pro 版）** | 全部 | 100% | 主词典编码形如 `shǒu;sh`，扩展包为 `shǒu` | 辅助码版主词典的底层音节表含 `;aux` 后缀，纯拼音词库字面音节与之完全不交 |

---

## 3. 真实 `librime 1.13.1` 隔离部署与检索实测

使用固定 `librime 1.13.1`（`RimeStartMaintenance` + `script_translator` + `translator/packs: [sub_test]`）在独立沙箱目录实测两类典型挂载场景：

1. **带声调主词典 + 含少量缺失音节（`wei`、`rōng`）的 `packs` 词典**：
   - **编译结果**：`test_wx.prism.bin`、`primary.table.bin`、`sub_test.table.bin` **全部编译成功**，不会拖垮整表或破坏主词典；
   - **核心行为**：`librime` `entry_collector.cc:199` 对缺失音节词条逐条输出日志 `dropping entry '...' with invalid syllable: wei/rōng` 并丢弃该词条作为整词候选；其余 **99.614%** 音节合法的词条全部正常编入 `sub_test.table.bin` 并可整词检索。
2. **带辅助码主词典（`shǒu;sh` + `speller/algebra: xform/;.*$//`）+ 无辅助码带调 `packs` 词典**：
   - **核心行为**：`speller/algebra` 仅将主词典音节映射为按键串写入 `prism.bin`；`packs` 词表编译时仍严格校验词条音节是否存在于主词典字面 `Syllabary`。因此无 `;aux` 的词条在辅助码主词典下被 `entry_collector.cc:199` **100% 丢弃**（`dropping entry '守岸人' with invalid syllable: shǒu`）。

---

## 4. 落地适配架构（PR 05 已同步实现）

基于上述实测证据，采用**「默认严格校验 + 高兼容度（≥90%）经用户审阅确认后跳过少量不兼容词条 + 严禁猜读音」**方案（对应规划方案 1）：

1. **绝不篡改源缓存、绝不猜测读音**：
   - `dictionary-subscriptions/<id>/<sha256>.dict.yaml` 永久保留上游原始 UTF-8 文本与 SHA256；
   - 不对多音字、角色译名或轻声音节自动套用单字默认声调。
2. **区分“少量词条越界（≥90% 兼容）”与“版本选错（<90% 兼容）”**：
   - 当兼容率 `< 90%`（例如误将无声调 `moe_plain` 挂到带声调万象，或将无辅助码词库挂到 `;aux` 辅助码主词典）时，**强制硬性拒绝**，防止生成空壳或错误词表；
   - 当兼容率 `>= 90%` 且存在少量越界音节（如 `moe.dict.yaml` 在单字表下的 99.61% 兼容度）时，`AnalyzeCompatibility` 输出精确统计（总词条、兼容数、跳过数、缺失音节列表与前 10 条样本），用户在界面与 `ChangeReview` 明确确认后，生成仅含兼容词条的 `sub_<id>.dict.yaml` 并在表头写入审计注释。
3. **所有权校验、订阅更新与版本回退闭环**：
   - `DictionarySubscription` 新增向后兼容的 `SkipIncompatible` 与 `InstalledHash` 字段：
     - `RequireOwned` 按 `InstalledHash` 校验已挂载文件，即便启用了过滤挂载，用户一旦手动向 `sub_<id>.dict.yaml` 添加个人词条，下次更新/回退仍能准确识别并拒绝覆盖；
     - 后续 `PreviewImport`（检查更新）与 `PreviewRollback`（切换历史版本）自动对所有已启用方案重算允许音节交集并刷新 `InstalledHash`，全程经备份与变更预览事务落盘。
4. **同步修复 3 项静态健壮性缺陷**：
   - `PreviewRemove` 改为按 YAML 非注释标识符边界匹配 `sub_<id>`，修复启用 `sub_moe_plain` 后误拦删除 `sub_moe` 的前缀碰撞缺陷；
   - 方案翻译器检查支持 `script_translator@*` 命名实例；
   - `DictionaryText.Parse` 支持四列 `[text, code, weight, stem]` 只读解析及连字符 `-` 编码字符。
