# TSF 编辑会话嵌套丢字、COM 引用循环泄漏与 WeaselUI 边界安全缺陷

日期：2026-12-06。状态：全仓代码审查确认，纳入 PR 12 修复。

## 实际证据

1. **TSF `DoEditSession` 嵌套异步会话导致直出丢字与顶字丢预编辑（P0）**：
   - `WeaselTSF/EditSession.cpp:26-55` 与 `WeaselTSF/Composition.cpp:62-134`：`WeaselTSF::DoEditSession(TfEditCookie ec)` 已持有读写 `TfEditCookie`，却再次异步请求 `_StartComposition` / `_InsertText` / `_EndComposition`；当 `_pComposition == nullptr` 时异步 `_StartComposition` 排队未执行，紧随其后的 `_InsertText` 因 `_pComposition` 仍为空直接放弃写入，导致标点/短语直出丢字，且满码顶字连打时新 `inline_preedit` 随旧组合一并终结丢失。
2. **TSF 野指针、静态 `BSTR` 重释、后台裸线程 UAF 与永久引用泄漏（P0/P1）**：
   - `WeaselTSF/Compartment.cpp:184-211`：未初始化局部指针 `pCompartment` 在 `if` 块外无条件 `Release()`；
   - `WeaselTSF/CandidateList.cpp:60-66, 133`：`GetDescription` 返回 `static BSTR` 导致调用方二次释放崩溃，`GetString` 多传 `+ 1` 把结尾 NUL 计入 `BSTR` 长度；
   - `WeaselTSF/WeaselTSF.cpp:264-271`：`_EnsureServerConnected` 分离线程捕获裸 `this` 无锁调 `_Reconnect()` 及 STA COM 接口；
   - `WeaselTSF/WeaselTSF.cpp:35, 104-113`、`LanguageBar.cpp:380`、`Compartment.cpp:219`：`new`（初始 `_cRef = 1`）直接赋给 `CComPtr` 使计数翻倍、`WeaselTSF <-> CCandidateList / CLangBarItemButton` 双向强引用、`Deactivate()` 漏调 `_UninitThreadFocusSink()`，导致实例与 TLS 槽永久泄漏；
   - `WeaselTSF/dllmain.cpp:64`：`DLL_PROCESS_ATTACH` 覆盖宿主 `SetUnhandledExceptionFilter`；
   - `WeaselTSF/TextEditSink.cpp:35-44`：每键泄漏 `ITfRange`，鼠标点走光标漏调 `m_client.ClearComposition()`；零高/`(0,0)` 光标阻塞 `_FlushPendingUI`。
3. **WeaselUI / WeaselIME 越界、异常穿透与图层顺序错误（P0/P1）**：
   - `WeaselUI/GdiplusBlur.cpp:73-143, 324-371`：`w <= 2 * r`、`h <= 2 * r` 或负半径时堆缓冲区越界写；
   - `include/WeaselUtility.h:311-324`、`DirectWriteResources.cpp:242-270`、`WeaselPanel.cpp:1314-1498`：`ComException` 不继承 `std::exception` 穿透 `WndProc`/COM 边界，且 `DoPaint` 裸 GDI 句柄异常泄漏；
   - `WeaselUI/WeaselPanel.cpp:1395-1404`：`z < 0`（`below = true`）立绘在面板区域内后于候选底板绘制，错误盖住底板；
   - `WeaselUI/SkinPackage.cpp:72-94`：二次 `ApplyStyle` 处理局部 `styleOverride` 时清空 `skin_frame_image` 并重置未指定字段；
   - `WeaselUI/StandardLayout.cpp:92-99`：`_range` 未重置且 `substr(_range.start, _range.end)` 传错参数抛 `std::out_of_range`；`WeaselPanel.cpp:1257` `comments.at(i)` 无界检查；静态定时器 `timer`/`ptimer` 悬垂、`m_layout` 空指针、`EndDraw` 递归、`highlighted` 越界；
   - `WeaselIME/WeaselIME.cpp:249-474`：256 字符固定栈缓冲 `wcscpy_s` `__fastfail`、`ImmLockIMC` 未判空、x64 `cbWndExtra` 仅分配 8 字节。

## 影响范围与处置计划

- 影响 `WeaselTSF`、`WeaselIME`、`WeaselUI`、`include/WeaselUtility.h`。
- 统一纳入 [12-tsf-ui-safety-and-upstream-sync.md](../pr-plans/12-tsf-ui-safety-and-upstream-sync.md)，严守 `UIStyle::serialize` 字节序及 `tools/test-upstream-adaptations.ps1` / `tools/test-native-regressions.ps1` 负控制锚点，并同步语义合入上游至 `78ca35b`。
