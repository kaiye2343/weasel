# PR 08：渲染后端决策验证（GDI/D2D 优化后对比 DComp）

状态：暂缓迁移，维持 GDI Layered Window 默认｜优先级：P3｜依赖：PR 02 基线与 PR 03 前端变宽缓存优化

## 目标

在完成 PR 02（真实阶段测量）与 PR 03（修复现有 GDI/D2D 路径在长句变宽时 `m_skin_base_pixels` 失效及 CPU 阴影重算问题）之后，用同条件实测数据客观裁定：是否仍有必要继续投入 `codex/dcomp-skin-migration` 分支的 DirectComposition / Direct2D 窗口合成迁移，抑或正式归档实验分支、长期保持优化后的 GDI + DirectWrite 路径。

## 代码审查判断

1. 现有主分支 `WeaselUI/WeaselPanel.cpp` 采用 `UpdateLayeredWindow`（`ULW_ALPHA`）+ DirectWrite 文字绘制 + GDI+ PARGB 装饰图缩放缓存。该路径在 AppContainer（Windows 搜索框）、多显示器 DPI 切换、远端桌面/软件渲染及无 GPU 沙箱下兼容性最稳健。
2. 此前认为 GDI 后端可能拖慢长串输入，很大程度源于本次在 PR 03 中查明的「候选框宽度变化导致整图背景 + 阴影高斯模糊每键重算」，而非 `UpdateLayeredWindow` 提交本身（在静态缓存命中的预览基准中，帧构建与提交耗时已经很低）。
3. `codex/dcomp-skin-migration` 尚未完成九宫格框体、框外多层装饰溢出裁剪/扩展、命中穿透、设备丢失（`DXGI_ERROR_DEVICE_REMOVED`）恢复、多屏不同 DPI 漫游以及低完整性 AppContainer 宿主下的稳定性验证；过早合入或暴露设置开关风险远大于收益。

## 实施步骤（仅在 PR 03 完成后执行评估）

1. **检查 PR 03 优化后的前端阶段指标**：
   - 若 PR 03 修复变宽模板缓存与磁盘 stat 后，在 96/144/192 DPI 含 3 层装饰 + 阴影的长句逐键模拟中，`Layout + ResourcePrepare + PaintSubmit` 的 P95 已稳定低于 2～3 ms（远小于单帧 16.6 ms 及人手击键间隔），则直接做出**「停止/封存 DComp 迁移，保留现有默认后端」**的正式架构决策（记录 ADR / 更新 `RENDERER-EVALUATION.md`）。
2. **仅当 PR 03 后前端合成仍构成可测瓶颈时，开展同条件对照实验**：
   - 在独立分支（不污染 `shorekeeper`）使用完全一致的候选序列、守岸人 3 层 PNG、144/192 DPI 与真实窗口呈现（包含 `DwmFlush` / SwapChain Present 完成，而非仅测 CPU 命令录制或 WARP 读回），对比：
     - 帧提交时间与真实屏幕完成时间；
     - 显存/工作集占用（注意多宿主进程同时加载 `weasel.dll` 时每个进程创建 D3D11/DComp 设备的内存乘数效应！）；
     - 模拟 `DXGI_ERROR_DEVICE_REMOVED` 自动无感恢复、AppContainer 宿主兼容性与跨屏拖动表现。
3. **输出最终决策文档**：明确结论为「维持 GDI 默认并归档实验分支」或「立项下一阶段完整迁移规格」。未通过全部兼容性门槛前，不在设置中心开放渲染后端切换开关。

## 验收标准

- 决策结论完全基于 PR 02/03 后的真实同条件测量，包含多进程内存开销与 AppContainer 兼容性评估。
- 主分支默认行为稳定不变，不安装未验收实验版。

---

## 历史批次记录（2026-10-30）

既有 WARP/D2D+读回只是合成微基准，没有完整 DComp 窗口呈现／设备恢复和新同条件端到端数据；PR 02 新原生基线受阻。维持现有 GDI 默认，不把提交时间或已有编译通过作为迁移收益；本轮没有重跑完整后端对照，不新增设置开关。该项仍非完整迁移验收。
