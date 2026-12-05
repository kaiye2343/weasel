# PR 03：长串输入热点优化（前端变宽重绘与核心边界）

状态：已完成本仓库前端无损热路径优化与回归补强｜优先级：P1｜依赖：PR 02（`3491787`）

## 目标

基于 PR 02 的可重复基线与阶段耗时归属，消除长串连续输入时**本仓库可控的前端每键重绘与元数据开销**，并评估外部 `librime` 核心查表组句热点是否存在不破坏输入语义与学习能力的安全优化空间。

## 本次代码审查新发现（此前未识别的前端长串瓶颈）

此前文档仅关注外部 `librime` 的 `ScriptTranslation::MakeSentence` 热点，认为前端已有静态皮肤缓存 `m_skin_base_pixels`。但本次审查 `WeaselUI/WeaselPanel.cpp` 发现，**在长串连续打字场景下，现有前端缓存几乎完全失效**：

1. **候选框随拼音变宽导致 `m_skin_base_pixels` 命中率接近 0%**：
   - `WeaselPanel.cpp:1337-1341` 判定 `baseHit` 要求 `m_skin_base_size == base_size && m_skin_base_rect == backrc`。
   - 用户输入长句时，每敲入一个字母，首选整句候选和预编辑串增长，`base_size.cx` 与 `backrc.right` 几乎每键都在变大（在高 DPI 下宽度常达 800～1500 px）。
   - 一旦 `baseHit == false`（`:1345-1376`），UI 线程每键都会：
     1. 重新执行 `_HighlightText(..., m_style.shadow_color, ...)`，在有阴影半径（如守岸人 `shadowRadius: 6`，144 DPI 下为 9px）时对整张大图执行 **CPU 高斯模糊（`GdiplusBlur`）** 与圆角虚线描边；
     2. 重新释放并拷贝整块 `m_skin_base_pixels`；
     3. 在 `DoPaint`（`:1281`）分配一次全尺寸 `DIBSection` 后，又在 `_LayerUpdate`（`:1599-1626`）再分配第二张全尺寸 `skinBitmap` `DIBSection`，通过 GDI+ `Flush(FlushIntentionSync)` 同步合成底层与顶层装饰图。
2. **每键 UI 线程同步查询 3～4 次磁盘文件修改时间**：
   - `WeaselPanel::Refresh() -> _ResizeWindow() -> _UpdateSkinGeometry()`（`:139-140, 154-159`）在每次按键刷新时，无条件对框体图与每张装饰图调用 `std::filesystem::last_write_time`。
   - 实际上服务端发布的皮肤资源已是内容寻址不可变副本（文件名即 SHA256），且非预览模式下样式未变时无需每键触发磁盘元数据系统调用（受杀毒软件/容器文件系统拦截时易放大尾延迟）。
3. **外部核心边界（`librime 1.13.1` + 万象 Lua）**：
   - 固定预编译 `rime.dll`（1.13.1）内部的 `Table::Query` / `MakeSentence` 不在本仓库源码树内直接编译；还需核查 `RimeWithWeasel.cpp` 在构造候选与注释（`:996 ContextResponse`）时是否存在重复配置读取或多余字符串转换。

## 实施步骤

### 阶段 1：验证各热点真实占比（前置门禁）

1. 使用 PR 02 的阶段探针与长串预览基准（扩展 `WeaselSkinPreview --performance-test` 增加**逐帧递增候选宽度**的长句打字模拟用例，对比固定宽度切换高亮用例），量化 `BackgroundRebuild` 次数、`FileMetadata` 次数、`Layout` 与 `PaintSubmit` 的 P50/P95/Max。
2. 用 PR 02 的 `LongInputBaseline` 量化纯核心 `CoreProcessKey` 在不同串长（16/32/64/96/128）下的耗时曲线。

### 阶段 2：本仓库前端与桥接层无损优化（仅对阶段 1 证实有收益的项实施）

1. **消除每键磁盘 `last_write_time` 轮询**：
   - 在 `_UpdateSkinGeometry()` 中，当 `m_style` 未发生变化、此前未处于加载失败重试期（`!m_skin_load_failed`）且非预览热编辑模式（或已确认路径位于发布缓存目录）时，直接复用已解码的 `m_skin_bitmaps` 与 `m_skin_stamps`，将每键 `FileMetadata` 计数降至 0（样式切换或 `ReloadSkin` 时仍完整校验时间戳）。
2. **优化变宽场景下的阴影框体与装饰合成**：
   - 针对纯色背景 + 固定圆角 + 固定 `shadow_radius` + 固定边框样式（`frame == null` 或九宫格 `frame`）：圆角四角与阴影边缘在水平/垂直方向是可九宫格复用（9-patch corner/edge tiling）的固定模板！仅在 DPI 或样式变化时生成一次小尺寸圆角阴影九宫格模板，候选框变宽时通过内存块拉伸/平铺快速填充，避免每键对百万级像素跑全图 `GdiplusBlur`。
   - 复用持久化工作缓冲（grow-only / 带上限回收的 `DIBSection` 缓冲），消除每键两次 `CreateDIBSection` + `DeleteObject` 内核对象抖动。
3. **保持像素与视觉契约**：
   - 编写像素级对比测试（对比优化前后的圆角、虚线内缩边框 `borderInset`、阴影 alpha 过渡、上下层装饰图 PARGB 混合结果），确保视觉一致或最大通道误差在明确受控阈值（`<= 1/255`）内。

### 阶段 3：核心侧评估与诚实边界

1. 若 PR 02 证明超长拼音（如 >64 字母不选词）的主要耗时仍在预编译 `librime 1.13.1` 内部 `MakeSentence`：
   - 先检查 `RimeWithWeasel` 是否有每次按键重复 `config_open` 或冗余操作可消除；
   - 不得通过擅自关闭用户整句学习、调小词库、截断用户输入或降级语法模型来伪造跑分；
   - 若确需升级上游 `librime` 版本或定制编译 `librime`，须整理独立证据报告与风险评估交用户决策，不在本 PR 私自替换固定 `rime.dll`。

## 涉及文件

- `WeaselUI/WeaselPanel.h`、`WeaselUI/WeaselPanel.cpp`、`WeaselUI/GdiplusBlur.cpp`（只读或辅助模板）
- `WeaselSkinPreview/Preview.cpp`、`tests/` 新增变宽长句重绘基准与像素一致性回归
- `RimeWithWeasel/RimeWithWeasel.cpp`（仅当 `ContextResponse` 证实存在冗余开销时）

## 验收标准

- 同机器、同输入样本 ABBA 重复对照报告：变宽打字场景下 `FileMetadata` 每键由 3～4 降至 0，`PaintSubmit` P50/P95 显著下降并保留原始 CSV/JSON。
- 候选词内容、顺序、注释、高亮与鼠标命中矩形 100% 不变。
- 原有重绘回滚负控制（`--redraw-test`）、缩放缓存测试与全套 x64/Win32 CI 0 警告通过；隔离指标与用户实机长句打字体验分别报告。

## 实施结果（2026-12-05）

1. **消除每键磁盘 `last_write_time` 元数据系统调用（`WeaselUI/WeaselPanel.cpp`、`WeaselUI/WeaselPanel.h`）**：
   - 识别服务端发布的 SHA256 内容寻址不可变资产路径（`<64-hex>.<ext>`），在样式路径与已加载配置一致且未处于失败重试态时，永久跳过每键 `last_write_time` 查询（`FileMetadata == 0`）。
   - 对预览期非哈希本地源路径增加 1000 ms 轮询节流，并在 `ReloadPlacement()`（窗口由隐藏转显示）与 `_ReleaseSkinImages()` 时重置节流窗口；路径或配置一旦变更（如 `--redraw-test` 资源缺失回滚负控制）立即同步校验，保留完整回滚语义。
2. **高斯模糊阴影 L1 行主序连续遍历与零临时 `Gdiplus::Bitmap` 分配（`WeaselUI/GdiplusBlur.cpp`）**：
   - 将 `DoGaussianBlur` 中每帧新建 `Gdiplus::Bitmap` + `LockBits/UnlockBits` 替换为单次 `std::vector<BYTE>` 连续缓冲（无 `thread_local`/全局常驻内存，多宿主 TSF 进程空闲内存增量为 0）。
   - 新增 `boxBlurT_4_RowMajor` 行主序连续累加实现，替代原先 4 遍跨 `stride` 列主序跳跃访存，并与原算法保持 **100% 逐字节（bit-for-bit）算术等价**，确保 `Weasel.RenderHash` 像素哈希完全不变。
3. **变宽连续输入缓冲复用与异常安全（`WeaselUI/WeaselPanel.cpp`）**：
   - 将 `_HighlightText` 内静态裸指针 `pBitmapDropShadow` 改为局部 `std::unique_ptr<Gdiplus::Bitmap>`。
   - 在 `DoPaint` 静态底图未命中时，使用 `m_skin_base_pixels.clear()`（保持 `_SkinResourceBytes()` 统计为 0，同时保留 `<= 8 MiB` 容量）替代每键 `swap` 释放重分配，消除候选窗逐键变宽时的堆抖动；同时保持 `DoPaint` 局部 `DIBSection` 生命周期，避免 `D2DERR_RECREATE_TARGET` 递归 `Refresh()` 重入风险。
4. **基准与回归补强（`WeaselSkinPreview/Preview.cpp`）**：
   - `--performance-test` 新增 `growing`（逐键递增串长与候选宽度）工作负载；
   - `--redraw-test` 新增 8 步连续变宽重绘断言：验证热输入期间 `FileMetadata` 零冗余轮询，且变宽后缓存底图与禁用缓存重绘 `RenderHash` 逐像素完全一致。
5. **核心与桥接层核查结论**：
   - 审查 `RimeWithWeasel.cpp:_Respond` 确认 `body` 已预留 4096 字节且 `style` 仅在首次同步时序列化，无每键重复配置读取；超长不选词拼音的核心耗时位于外部预编译 `librime 1.13.1` 内部 `MakeSentence`，按仓库规范不篡改词库/学习开关、不私自替换固定 `rime.dll`。

---

## 历史批次记录（2026-10-30）

PR 02 原生隔离校验受阻；历史热点在外部固定 librime 核心，目前没有本仓库可安全修改且有收益证据的热点，保持未实施，不以小合成夹具代替目标万象基线。
