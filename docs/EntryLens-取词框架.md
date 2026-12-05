# EntryLens · 客户端层「文本获取」核心框架

> 状态：**已实现并稳定运行**（0.9 起）｜ 参考实现：STranslate 2.0.12（MIT）
>
> 落地现状（2026-12-05 校对）：
> - 三级降级链按本文实现（`Helpers/TextCapturePipeline.cs` + `ClipboardHelper` + `ScreenCaptureWindow`）。
> - 触发方式只做了**快捷键 + 鼠标中键/侧键**；本文提到的「鼠标拖拽 / IBeam 光标手势自动触发」**未实现**（`MouseHookService` 在 0.11.1 随死代码清理删除）。
> - OCR 由「多种引擎并选」收敛为 **微信 OCR（默认）+ RapidOCR（备选）**，系统 OCR / 视觉模型两条链已在 0.9.3 移除。
>
> 本文只覆盖客户端层的「文本获取」子系统，不涉及 AI 编排、弹窗渲染、服务端 Agent。

---

## 1. 结论先行

客户端取词采用 **「UIA 优先 + 剪贴板回退 + 截屏 OCR 兜底」的三级降级链**，与项目书 4.1 一致。但在「如何检测用户选中了文本」这件事上，**改用了 STranslate 更成熟的方案**：

| 决策点 | 项目书原案 | 本框架（参考 STranslate） | 理由 |
|---|---|---|---|
| 触发方式 | `RegisterHotKey` 全局单键 | `WH_MOUSE_LL` 鼠标钩子 + 手势识别（拖拽/IBeam 光标） | 划词工具本质是「鼠标选中后触发」，钩子天然贴合；热键留给「未选中→OCR」的兜底入口 |
| 取词顺序 | L1 UIA → L2 剪贴板 → L3 OCR | **UIA → 剪贴板（同一函数内联降级）**，OCR 独立 | STranslate 把 UIA 失败后自动 `SendCtrlCV` 读剪贴板做进一个函数，比两套独立逻辑更简洁、更少竞态 |
| 剪贴板污染 | 快照还原 | **不还原，改加「忽略标记」**（`Clipboard Viewer Ignore` + `ExcludeClipboardContentFromMonitorProcessing`） | 还原有 TOCTOU 竞态（用户中途复制会覆盖）；加标记让 Ditto/Win+V 云剪贴板主动跳过，零污染且无竞态 |
| 取词超时 | 未细化 | UIA 最多 250ms + 剪贴板轮询 500ms，超时返回 null | 避免 UIA 跨进程卡死阻塞触发线程 |

---

## 2. 三级降级链（最终版）

```
鼠标左键拖动/双击结束（WH_MOUSE_LL 手势识别）
        │
        ▼
   TextCapturePipeline.GetSelectedTextAsync(timeout)
        │
        ├─① UiaTextReader.TryGetSelectedTextAsync(≤250ms)
        │      命中非空 ──────────────────────────→ 返回文本
        │      失败/空/超时
        ▼
   ┌─② 校验前台窗口未切换（防误发复制到新窗口）
   ├─ 记录原剪贴板文本 + 序列号 GetClipboardSequenceNumber
   ├─ SendInput 模拟 Ctrl+C（同批次清理修饰键）
   ├─ 轮询序列号变化（10ms 间隔，≤500ms）
   ├─ 序列号变化 → 读文本 + 追加「忽略标记」→ 返回
   └─ 序列号不变（= 用户没选中）──────────────→ 返回 null
        │
        ▼ null（确认无文本选区）
   ③ 快捷键触发截图 OCR（框选 → Windows.Media.Ocr）──→ 返回文本
```

**关键：② 的返回值语义**（复用项目书 4.1 的「剪贴板是消歧器」思想）：
- 序列号变化 → 有选中文本，返回。
- 序列号不变 → 确认「无选区」，才允许进入 ③ 截图。这样微信/Excel 等 UIA 取不到的程序，选中文字也能正确走 ②，而不是被误判「没选中」弹截图。

---

## 3. 核心类设计

### 3.1 分层结构

```
Hooks/                        # 鼠标触发（实际只实现了中键/侧键）
  MouseTriggerService.cs      #   MouseKeyHook 封装；按钮直出，不解析 MSLLHOOKSTRUCT
  （MouseHookService / 手势识别：仅设计，未实现；0.11.1 已作为死代码删除）
Helpers/                      # 取词底座（移用 STranslate）
  UiaTextReader.cs            #   UIA TextPattern 读选区（MTA 线程池）
  ClipboardHelper.cs          #   SendCtrlCV + 序列号轮询 + 忽略标记
  TextCapturePipeline.cs      #   ★ 本框架新增：串起三级降级（见 3.3）
Core/
  TextCaptureResult.cs        #   统一返回：Text / Source(L1|L2|L3) / ElapsedMs
```

### 3.2 移用的两个底座（源码级复用，改最小）

| 文件 | 移用自 | 改动 |
|---|---|---|
| ~~`MouseHookService`~~ | STranslate `Services/MouseHookService.cs` | **未接入**：实际触发走 `MouseTriggerService`，手势自动触发没做 |
| ~~`MouseSelectionGestureDetector`~~ | 同上（内部类） | **未接入**，随 MouseHookService 一起删除 |
| `UiaTextReader` | STranslate `Helpers/UiaTextReader.cs` | 原样保留（依赖 `System.Windows.Automation`，需在 csproj 启用 WPF） |
| `ClipboardHelper` | STranslate `Helpers/ClipboardHelper.cs` | 原样保留（依赖 CsWin32 生成的 `Windows.Win32`） |

> 这四个文件是 STranslate 取词子系统的精华，MIT 协议允许商用/闭源，逐行可读可讲，正好作为面试「我读过并改过业界实现」的素材。

### 3.3 TextCapturePipeline（本框架新增的粘合层）

```csharp
public sealed class TextCapturePipeline
{
    private readonly UiaTextReader _uia = new();
    // 单键：全链路串行化，避免并发取词互相污染剪贴板
    private readonly SemaphoreSlim _captureLock = new(1, 1);

    public async Task<TextCaptureResult> CaptureAsync(
        int timeoutMs = 500, CancellationToken ct = default)
    {
        await _captureLock.WaitAsync(ct);
        try
        {
            var sw = Stopwatch.StartNew();

            // ① UIA
            var text = await _uia.TryGetSelectedTextAsync(timeoutMs, ct);
            if (!string.IsNullOrWhiteSpace(text))
                return new(text, CaptureSource.Uia, sw.ElapsedMilliseconds);

            // ② 剪贴板（ClipboardHelper.GetSelectedTextAsync 内部已做窗口校验+序列号判定）
            text = await ClipboardHelper.GetSelectedTextAsync(timeoutMs, ct);
            if (!string.IsNullOrWhiteSpace(text))
                return new(text, CaptureSource.Clipboard, sw.ElapsedMilliseconds);

            // ③ 返回 null 表示「无选区」，由调用方决定是否走 OCR
            return TextCaptureResult.Empty(sw.ElapsedMilliseconds);
        }
        finally { _captureLock.Release(); }
    }
}

public enum CaptureSource { Uia, Clipboard, Ocr }

public sealed record TextCaptureResult(
    string? Text, CaptureSource Source, long ElapsedMs)
{
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
    public static TextCaptureResult Empty(long ms) => new(null, CaptureSource.Uia, ms);
}
```

### 3.4 OCR（L3，独立触发，不入取词管线）

与 STranslate 一致，OCR 走 **`Windows.Media.Ocr`**（系统内建、免分发）。项目书补充了 RapidOCR 兜底——MVP 阶段先只上 Windows.Media.Ocr，RapidOCR 留到 v1。

```csharp
public sealed class ScreenOcrService
{
    // 截图：先抓整屏帧 → 用户框选 → 裁剪区域
    // OCR：OcrEngine.TryCreateFromLanguage + RecognizeAsync(bitmap)
    public async Task<string?> CaptureRegionToTextAsync(CancellationToken ct);
}
```

- 混合 DPI 换算：按 `GetDpiForMonitor` 逐屏换算坐标（项目书 4.4/风险表已有，此处复用）。

---

## 4. 关键实现细节（面试必讲点）

### 4.1 为什么 UIA 优先，且要放独立线程

- UIA 跨进程调用（尤其 Chromium/Electron 目标）可能卡死。`UiaTextReader` 用 `Task.Run`（线程池 MTA 线程）+ `WaitAsync(≤250ms)` 超时，超时即放弃、回退剪贴板。
- `AutomationElement.FocusedElement` 只能拿到焦点元素，但网页里焦点常在可聚焦容器上、不支持 TextPattern，所以 `FindSelectionSource` 向上遍历父节点找最近的 `IsTextPatternAvailable` 元素。

### 4.2 为什么剪贴板取词用「序列号判定」而非「直接读」

- `GetClipboardSequenceNumber()` 是系统级单调递增序号。模拟 Ctrl+C 后：
  - 序号变 → 目标程序真的把选区写入了剪贴板 → 读文本。
  - 序号不变 → 没选中任何东西 → 返回 null，进入 OCR。
- 这天然区分了「选到了（但不暴露 TextPattern）」和「没选到」，正是项目书 4.1 里 L2「消歧器」的落地实现。

### 4.3 为什么用「忽略标记」而非「快照还原」

项目书原写「IDataObject 快照还原」。实测还原有竞态：从「发 Ctrl+C」到「还原」之间有 30~500ms 窗口，用户此刻手动复制会先写剪贴板、再被我们的快照覆盖，导致用户数据丢失。STranslate 改为**追加忽略标记**：

- `Clipboard Viewer Ignore`：Ditto 等历史工具识别后跳过记录。
- `ExcludeClipboardContentFromMonitorProcessing`：Win+V 历史与云剪贴板识别后跳过。

零污染、无竞态、不覆盖用户数据。**这是对项目书 4.4 的一处修正，需在项目书同步。**

### 4.4 SendInput 模拟 Ctrl+C 的坑（移用 STranslate 的成熟解法）

- 必须**同批次**先释放 Ctrl/Shift/Alt/Win 所有修饰键，再发 Ctrl+C，否则残留的按住键会触发菜单/快捷键。
- 用未分配虚拟键 `0xE8` 作 MenuMaskKey 抑制 Alt/Win 菜单。
- 发送前记录前台窗口，发送后若窗口变了则不读（用户可能已切窗）。
- 部分发送（权限不足）要尽力释放按住的键再抛异常。

---

## 5. 与项目书技术选型的对照与修正

| 项目书条目 | 判定 | 说明 |
|---|---|---|
| 热键 `RegisterHotKey` | **修正** | 划词主路径改 `WH_MOUSE_LL` 钩子 + 手势；热键保留作 OCR 入口与显式触发 |
| L2 剪贴板「快照还原」 | **修正** | 改「忽略标记」方案，理由见 4.3 |
| `SharpHook` | 简化 | 鼠标钩子 STranslate 直接 P/Invoke `SetWindowsHookEx`，无需引入 SharpHook；键盘热键才需（可先用 `RegisterHotKey`） |
| `FlaUI.UIA3` | 简化 | 取词只需 `System.Windows.Automation` 自带 TextPattern，暂不引 FlaUI（STranslate 亦未用） |
| `Microsoft.Windows.CsWin32` | 保留 | ClipboardHelper 依赖其生成的 `Windows.Win32.*` |
| OCR `Windows.Media.Ocr` | 保留 | MVP 先不引 RapidOCR |

---

## 6. MVP 落地顺序（对应项目书 M1）

1. 建 WPF 项目（.NET 8，`UseWPF=true`，引 `Microsoft.Windows.CsWin32`）。
2. 移入 `UiaTextReader` + `ClipboardHelper`，先跑通「热键触发 → 取词 → 弹 MessageBox 显示」。
3. 移入 `MouseHookService` + 手势识别，实现「划词即触发」。
4. 写 `TextCapturePipeline` 串起三级降级 + 埋点计时（ElapsedMs 直接作为后续 P95 延迟数据源）。
5. 在 ≥12 款软件实测取词成功率（产出项目书 7 的量化数据）。

---

## 7. 依赖与许可

- 移用文件来源：STranslate（<https://github.com/STranslate/STranslate>），MIT License，可自由使用/修改/商用，保留版权声明即可。
- 引用库：`Microsoft.Windows.CsWin32`（MIT）。
