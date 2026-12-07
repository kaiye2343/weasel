# PR 12：TSF/IME 防丢字、COM 生命周期与 WeaselUI 安全修复（含上游同步至 `78ca35b`）

状态：已完成代码与上游同步（提交 `ebf7bcb`，待 CI 双架构编译与实机验收）｜优先级：P0/P1｜关联问题单：[2026-12-06-tsf-edit-session-com-and-ui-safety.md](../issues/2026-12-06-tsf-edit-session-com-and-ui-safety.md)

## 目标

修复 TSF 嵌套异步编辑会话导致的直出丢字与顶字丢预编辑，根治 TSF COM 引用计数泄漏与野指针，修复 `WeaselUI` / `WeaselIME` 缓冲区越界、异常穿透与图层绘制顺序，并语义移植上游至 `78ca35b` 的相关修复。

## 实施范围

1. **TSF 编辑会话与焦点/光标同步（`WeaselTSF/`）**：
   - 在 `DoEditSession(TfEditCookie ec)` 已持有读写 Cookie 时直接同步执行组合启动、文本插入、组合终结与新 `inline_preedit` 承接，消除异步排队导致的空 `_pComposition` 丢字；
   - 修复零高度或 `(0,0)` 光标阻塞 `_FlushPendingUI`、`OnEndEdit` `ITfRange` 泄漏与鼠标点走漏调 `m_client.ClearComposition()`。
2. **TSF COM 生命周期与线程安全（`WeaselTSF/`）**：
   - 统一使用 `CComPtr::Attach(new ...)` 消除初始引用计数翻倍，打破 `WeaselTSF <-> CCandidateList / CLangBarItemButton` 强引用循环，在 `Deactivate()` 补调 `_UninitThreadFocusSink()` 并校正 Cookie 哨兵；
   - 修复 `Compartment.cpp` 未初始化指针 `Release()`、`CandidateList.cpp` `SysAllocString` 返回独立 `BSTR` 与 `GetString` 精确字符长度；
   - 移除 `dllmain.cpp` `SetUnhandledExceptionFilter`，修复 `_EnsureServerConnected` 裸线程 UAF 与按键状态静态全局竞争。
3. **渲染引擎、IMM32 与上游精选同步（`WeaselUI/`、`WeaselIME/`）**：
   - 修复 `GdiplusBlur.cpp` 在 `w <= 2 * r`、`h <= 2 * r` 及 `radius <= 0` 下的越界写；
   - 令 `ComException` 继承 `std::exception` 并在 UI/COM 边界兜底捕获，为 `DoPaint` GDI 对象补 RAII 守卫；
   - 修正 `WeaselPanel::DoPaint` 中 `z < 0`（`below = true`）装饰层先于候选窗底板合成（确保不破坏 `--redraw-test` 像素回归），修复 `SkinPackage::ApplyStyle` 局部 `styleOverride` 保留已有 `frame` 与未覆盖字段；
   - 修复 `StandardLayout::GetPreeditSize` `_range` 重置与 `substr` 长度计算、`comments` 边界、实例级定时器、空 `m_layout` 守卫、`EndDraw` 非递归重算、`highlighted` 边界，以及 `WeaselIME` 动态长度上屏、`ImmLockIMC` 判空与 x64 `2 * sizeof(LONG_PTR)`；
   - 语义合入上游 `d806ebe`、`1c67188`、`78af684`、`5070ef5`、`4210a7a`，归档 `docs/UPSTREAM-INTEGRATION-20261206.md`。

## 验收标准

- 严守 `include/WeaselIPCData.h` `UIStyle::serialize` 顺序、`WeaselPanel.h` 历史控制树编译兼容及 `WeaselUI.cpp` / `WeaselPanel.cpp` / `Composition.cpp` 全部负控制提取锚点。
