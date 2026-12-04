using System.Diagnostics;
using Serilog;
using TermQueryTool.Helpers;

namespace TermQueryTool.Services;

/// <summary>
/// 取词编排：把「取词 → 无选区则截图识别 → 流式查询 → 弹窗展示」串成一条流程。
/// 同时负责埋点（每次取词的来源/耗时/首字延迟写入 <see cref="CaptureStatsService"/>）。
/// </summary>
public sealed class CaptureCoordinator
{
    private readonly TextCapturePipeline _pipeline;
    private readonly ImageTextService _imageText;
    private readonly IQueryService _query;
    private readonly ResultPopupWindow _popup;
    private readonly CaptureStatsService _stats;

    private CancellationTokenSource? _inFlightCts;

    /// <summary>当前打开的截图框选窗（用于拦重复触发，避免按多次快捷键叠出多个窗口）。</summary>
    private ScreenCaptureWindow? _captureWindow;

    /// <summary>
    /// 弹窗展开锚点（屏幕物理像素）。在「按下快捷键/鼠标键」时记录，OCR 期间鼠标移动不影响定位；
    /// 截图框选模式下改用选区右下角，让弹窗贴着框选区域朝屏幕中心展开。
    /// </summary>
    private (int X, int Y)? _anchor;

    /// <summary>本次请求是否需要重新定位弹窗（编辑重查时不移动现有窗口）。</summary>
    private bool _repositionOnShow;

    public CaptureCoordinator(
        TextCapturePipeline pipeline,
        ImageTextService imageText,
        IQueryService query,
        ResultPopupWindow popup,
        CaptureStatsService stats)
    {
        _pipeline = pipeline;
        _imageText = imageText;
        _query = query;
        _popup = popup;
        _stats = stats;

        // 弹窗里「编辑 → 重查」直接复用同一条查询流程
        _popup.RetryRequested += text => _ = RunWithTextAsync(text);
    }

    /// <summary>状态文案变化（供主窗口状态栏显示）。</summary>
    public event Action<string>? StatusChanged;

    /// <summary>一次取词结束后触发（供界面刷新统计）。</summary>
    public event Action? CaptureCompleted;

    private void SetStatus(string text) => StatusChanged?.Invoke(text);

    /// <summary>
    /// 执行一次完整取词查询（取词 → 截图识别兜底 → 查询）。重复调用会取消上一次的在途请求。
    /// </summary>
    public async Task RunAsync()
    {
        // 已经在框选中又按了一次快捷键：把现有窗口提到最前即可，绝不再叠一个
        // （分层透明窗全屏叠起来会让用户以为程序卡死/没反应）。
        if (_captureWindow is { IsVisible: true } existing)
        {
            Log.Information("框选窗口已打开，忽略重复触发");
            try
            {
                existing.Activate();
            }
            catch
            {
                // 忽略激活失败
            }
            return;
        }

        var ct = BeginNewRequest().Token;
        var sw = Stopwatch.StartNew();

        // 锚点取"触发那一刻"的光标位置（物理像素），后面 OCR 期间鼠标再动也不会把弹窗带偏
        _anchor = GetCursorScreenPosition();
        _repositionOnShow = true;

        Log.Information("—— 收到取词请求 ——");
        Log.Debug("弹窗锚点（触发时）：({X},{Y})", _anchor.Value.X, _anchor.Value.Y);

        try
        {
            // ① 先取选区（L1 UIA → L2 剪贴板）
            var result = await _pipeline.CaptureAsync(timeoutMs: 500, ct);
            string? text = result.HasText ? result.Text : null;
            var source = result.Source;
            var captureMs = result.ElapsedMs;
            var lowQuality = false;

            Log.Information("取词结果：来源={Source} 有文本={HasText} 长度={Len} 耗时={Ms}ms",
                source, result.HasText, text?.Length ?? 0, captureMs);

            // ② 无选区 → 截图框选 + 识别
            if (string.IsNullOrWhiteSpace(text))
            {
                SetStatus("未取到选区，进入截图识别…");
                Log.Information("未取到选区，进入截图框选");

                var ocr = await CaptureScreenshotOcrAsync(ct);

                if (ocr is null)
                {
                    // 用户主动取消（Esc / 右键 / 框选太小），不弹提示，也不计入失败统计
                    Log.Information("截图流程被取消");
                    SetStatus("已取消截图");
                    return;
                }

                if (!ocr.Success)
                {
                    Log.Warning("截图识别失败：{Reason} / {Detail}", ocr.Reason, ocr.Detail);

                    SetStatus($"截图识别失败：{DescribeFailure(ocr.Reason)}");

                    // Detail 里通常是具体原因（例如「微信 OCR：不可用（缺少 xxx）」），
                    // 拼在通用提示后面，用户不用翻日志就知道该修什么。
                    var notice = string.IsNullOrWhiteSpace(ocr.Detail)
                        ? ocr.Hint
                        : $"{ocr.Hint}\n\n具体原因：{ocr.Detail}";

                    _popup.ClearAnswer();
                    _popup.ShowNotice("截图文字识别 · 失败", notice);
                    ShowPopup();

                    _stats.Record(new CaptureRecord(
                        DateTime.Now, CaptureSource.Ocr, sw.ElapsedMilliseconds, false, 0, null));
                    CaptureCompleted?.Invoke();
                    return;
                }

                text = ocr.Text!;
                source = CaptureSource.Ocr;
                captureMs = sw.ElapsedMilliseconds;
                lowQuality = ocr.LowQuality;

                if (ocr.LowQuality)
                {
                    SetStatus($"截图识别完成，但质量可能不佳（{text.Length} 字）");
                    Log.Warning("截图识别质量偏低，仍继续查询");
                }
                else
                {
                    SetStatus($"截图识别成功：{text.Length} 字");
                }

                Log.Information("截图识别成功：{Len} 字 低质量={Low}", text.Length, ocr.LowQuality);
            }

            // ③ 弹窗流式查询
            var firstTokenMs = await QueryAndShowAsync(text, ct, lowQuality);

            _stats.Record(new CaptureRecord(
                DateTime.Now, source, captureMs, true, text.Length, firstTokenMs));
            CaptureCompleted?.Invoke();
        }
        catch (OperationCanceledException)
        {
            Log.Information("取词流程被取消");
            SetStatus("已取消");
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    /// <summary>
    /// 直接用给定文本查询（弹窗内编辑后重查走这条，不计入取词统计）。
    /// </summary>
    public async Task RunWithTextAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var ct = BeginNewRequest().Token;

        // 编辑重查：弹窗已经开着，保持当前位置，不要因为光标在弹窗上而把它挪走
        _anchor = null;
        _repositionOnShow = false;

        try
        {
            await QueryAndShowAsync(text, ct);
        }
        catch (OperationCanceledException)
        {
            SetStatus("已取消");
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private CancellationTokenSource BeginNewRequest()
    {
        _inFlightCts?.Cancel();
        _inFlightCts = new CancellationTokenSource();
        return _inFlightCts;
    }

    /// <summary>执行查询并渲染，返回首字延迟（毫秒）。</summary>
    private async Task<long?> QueryAndShowAsync(string text, CancellationToken ct, bool lowQuality = false)
    {
        var sw = Stopwatch.StartNew();

        _popup.ClearAnswer();
        _popup.SetSource(text);
        _popup.SetQualityWarning(lowQuality, lowQuality ? OcrOutcome.LowQualityNote : null);

        if (_repositionOnShow || !_popup.IsVisible)
        {
            ShowPopup();
            _repositionOnShow = false;
        }

        long? firstTokenMs = null;
        await foreach (var chunk in _query.QueryStreamAsync(text, ct))
        {
            if (firstTokenMs is null)
            {
                firstTokenMs = sw.ElapsedMilliseconds;
                SetStatus($"首字延迟 {firstTokenMs}ms");
                Log.Information("首字延迟 {Ms}ms", firstTokenMs);
            }
            _popup.AppendAnswer(chunk);
        }

        _popup.FinishAnswer();

        sw.Stop();
        SetStatus($"完成（总 {sw.ElapsedMilliseconds}ms，首字 {firstTokenMs ?? 0}ms）");
        Log.Information("查询完成：总 {Total}ms 首字 {First}ms",
            sw.ElapsedMilliseconds, firstTokenMs ?? 0);

        return firstTokenMs;
    }

    private void ReportError(Exception ex)
    {
        Log.Error(ex, "查询流程异常");
        SetStatus($"异常：{ex.Message}");
        _popup.ClearAnswer();
        _popup.ShowNotice("查询出错", $"发生异常：\n{ex.Message}");
        _popup.ShowAtCursor();
    }

    /// <summary>
    /// 截图框选 + 识别。返回结果对象；用户取消框选返回 null。
    /// </summary>
    private async Task<OcrOutcome?> CaptureScreenshotOcrAsync(CancellationToken ct)
    {
        // 用 TaskCompletionSource 把「框选完成」的窗口事件桥接成异步等待
        var tcs = new TaskCompletionSource<ScreenRegion?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var captureWindow = new ScreenCaptureWindow();
        _captureWindow = captureWindow;

        // 每次重新挂事件，避免窗口复用导致的重复触发
        captureWindow.Captured += region => tcs.TrySetResult(region);
        captureWindow.Closed += (_, _) =>
        {
            _captureWindow = null;
            tcs.TrySetResult(null);
        };

        captureWindow.Show();

        var region = await tcs.Task;
        if (region is null || ct.IsCancellationRequested)
            return null;

        // 截图模式：锚点改用选区右下角，让弹窗贴着框选区域朝屏幕中心展开；
        // 框选在哪儿，弹窗就在那块区域的右下/左下/右上/左上。
        _anchor = (region.Right, region.Bottom);
        Log.Debug("弹窗锚点（选区右下角）：({X},{Y})", region.Right, region.Bottom);

        SetStatus("正在识别截图…");
        return await _imageText.RecognizeAsync(region, ct);
    }

    /// <summary>按锚点展开弹窗；没有锚点（编辑重查等）时退回当前鼠标位置。</summary>
    private void ShowPopup()
    {
        if (_anchor is { } anchor)
            _popup.ShowAt(anchor.X, anchor.Y);
        else
            _popup.ShowAtCursor();
    }

    /// <summary>当前鼠标的屏幕物理坐标（WinForms 已随 WPF 一起启用，省得再写 P/Invoke）。</summary>
    private static (int X, int Y) GetCursorScreenPosition()
    {
        var position = System.Windows.Forms.Cursor.Position;
        return (position.X, position.Y);
    }

    private static string DescribeFailure(OcrFailureReason reason) => reason switch
    {
        OcrFailureReason.NoEngine => "所选识别引擎不可用",
        OcrFailureReason.TooSmall => "框选区域太小",
        OcrFailureReason.CaptureFailed => "截图失败",
        OcrFailureReason.NoText => "未识别到文字",
        OcrFailureReason.EngineError => "识别引擎异常",
        _ => "未知原因",
    };

    /// <summary>取消在途请求（退出时调用）。</summary>
    public void Cancel() => _inFlightCts?.Cancel();
}
