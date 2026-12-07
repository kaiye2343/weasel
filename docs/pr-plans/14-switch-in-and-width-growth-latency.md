# PR 14：切出微顿消除与 10 字长句变宽 9-Slice 性能优化

状态：已完成代码优化（提交 `de8e639`，待 CI 预览性能基准与实机验收）｜优先级：P1｜关联问题单：[2026-12-06-diagnostics-hot-log-and-switch-latency.md](../issues/2026-12-06-diagnostics-hot-log-and-switch-latency.md)

## 目标

消除切换窗口新建会话时的重复 PNG 解码与磁盘同步开销，消除上屏销毁候选窗后的皮肤重解码，并用九宫格圆角阴影缓存消除 ~10 字后逐键变宽的全图高斯模糊重算。

## 实施范围

1. **服务端会话创建零 IO 快照复用（`RimeWithWeasel/`、`WeaselUI/SkinPackage.cpp`）**：
   - 在 `RimeWithWeaselHandler` 按 `(skin_root, skin_id, variant, base_style_signature)` 缓存已发布的 `UIStyle` 与 `placement.json` 快照；仅在部署、`ReloadSkin` 或皮肤配置变更时重新发布，使常规 `AddSession` 降为纯内存读取；
   - 去重 `LoadActiveSkin` 中的重复 `ImageBytes` 解码。
2. **客户端跨生命周期位图保留、图标缓存与布局去重（`WeaselUI/`、`WeaselTSF/`）**：
   - `WeaselPanel::OnDestroy` 保留已解码的内容寻址不可变皮肤位图缓存（仅在进程退出、样式切换或显式释放时清理）；
   - `CLangBarItemButton` 按图标路径缓存 `HICON`，`OnSetThreadFocus` 消除冗余重复探测；
   - 修复 `StandardLayout::GetTextSizeDW` 同一文本重复调用两次 `CreateTextLayout` 的开销。
3. **变宽候选窗圆角底板与阴影 9-Slice 模板缓存（`WeaselUI/WeaselPanel.cpp`）**：
   - 对固定圆角、边框与 `shadow_radius` 的纯色底板，按 `(dpi, radius, border, shadow_radius, colors)` 生成一次最小尺寸圆角阴影九宫格模板，变宽时通过角块拷贝与边缘行/列展开快速生成底图（小尺寸或非标准回退原路径），避免每键对百万像素跑全图 `DoGaussianBlur`，并保持像素一致性。

## 验收标准

- `WeaselSkinPreview --performance-test` 中 `growing` 变宽场景 `PaintSubmit` / `BackgroundRebuild` 耗时显著下降，且 `--redraw-test` 像素校验通过。
