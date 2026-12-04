using System.Diagnostics;
using Serilog;

namespace TermQueryTool.Helpers;

/// <summary>
/// 取词来源。
/// </summary>
public enum CaptureSource
{
    /// <summary>UIA TextPattern 直接读取选区。</summary>
    Uia,

    /// <summary>模拟 Ctrl+C 后从剪贴板读取。</summary>
    Clipboard,

    /// <summary>截屏框选 + OCR。</summary>
    Ocr,
}

/// <summary>
/// 取词统一返回结果。
/// </summary>
/// <param name="Text">取到的文本；无选区时为 null。</param>
/// <param name="Source">命中来源。</param>
/// <param name="ElapsedMs">取词耗时（毫秒），作 P95 延迟埋点数据源。</param>
public sealed record TextCaptureResult(string? Text, CaptureSource Source, long ElapsedMs)
{
    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    public static TextCaptureResult Empty(long ms) => new(null, CaptureSource.Uia, ms);
}

/// <summary>
/// 取词管线：UIA → 剪贴板，两级拿不到就返回空（由调用方决定是否走截图 OCR）。
///
/// 两级分开调用而不是合并，是为了能准确统计「L1 命中率 / L2 命中率」——
/// 项目书第 7 节的量化指标需要按来源分桶。
///
/// 单例串行化，避免并发取词互相污染剪贴板。
/// </summary>
public sealed class TextCapturePipeline
{
    private readonly UiaTextReader _uia = new();
    private readonly SemaphoreSlim _captureLock = new(1, 1);

    /// <summary>
    /// 执行取词。返回 <see cref="TextCaptureResult"/>；<see cref="TextCaptureResult.HasText"/> 为 false 表示确认无选区。
    /// </summary>
    /// <param name="timeoutMs">总超时（毫秒），默认 500。UIA 最多占其中 250ms。</param>
    public async Task<TextCaptureResult> CaptureAsync(int timeoutMs = 500, CancellationToken ct = default)
    {
        await _captureLock.WaitAsync(ct);
        try
        {
            var sw = Stopwatch.StartNew();

            // ① L1：UIA TextPattern。最快、最干净，不碰剪贴板
            var uiaBudget = Math.Min(250, timeoutMs);
            var uiaText = await _uia.TryGetSelectedTextAsync(uiaBudget, ct);
            Log.Debug("L1 UIA：{Result}（{Ms}ms）",
                string.IsNullOrWhiteSpace(uiaText) ? "未命中" : $"命中 {uiaText.Length} 字",
                sw.ElapsedMilliseconds);

            if (!string.IsNullOrWhiteSpace(uiaText))
                return new TextCaptureResult(uiaText, CaptureSource.Uia, sw.ElapsedMilliseconds);

            // ② L2：剪贴板（Ctrl+C + 序号比对 + 忽略标记防污染）
            var remaining = Math.Max(80, timeoutMs - (int)sw.ElapsedMilliseconds);
            var clipText = await ClipboardHelper.GetSelectedTextAsync(remaining, preferUia: false, ct);
            Log.Debug("L2 剪贴板：{Result}（{Ms}ms）",
                string.IsNullOrWhiteSpace(clipText) ? "未命中" : $"命中 {clipText.Length} 字",
                sw.ElapsedMilliseconds);

            if (!string.IsNullOrWhiteSpace(clipText))
                return new TextCaptureResult(clipText, CaptureSource.Clipboard, sw.ElapsedMilliseconds);

            Log.Information("两级取词均未命中，交给截图识别");
            return TextCaptureResult.Empty(sw.ElapsedMilliseconds);
        }
        finally
        {
            _captureLock.Release();
        }
    }
}
