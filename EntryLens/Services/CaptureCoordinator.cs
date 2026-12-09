using System.Diagnostics;
using System.Text;
using System.Windows.Threading;
using Serilog;
using EntryLens.Helpers;
using EntryLens.Services.Ocr;

namespace EntryLens.Services;

/// <summary>
/// 取词编排：把「取词 → 无选区则截图识别 → 流式查询 → 弹窗展示」串成一条流程。
///
/// 0.9.2 起支持嵌套查询：
/// - 如果最上层结果弹窗里有选中文本，快捷键直接用它作为查询词（不用重新框选）；
/// - 每次查询新开一个弹窗叠加，旧弹窗保留；
/// - 点弹窗外只关闭最上层，再点关闭下一层（由 <see cref="ResultPopupStack"/> 管理）。
/// </summary>
public sealed class CaptureCoordinator
{
    private readonly TextCapturePipeline _pipeline;
    private readonly ImageTextService _imageText;
    private readonly IQueryService _query;
    private readonly ChatQueryService _chat;
    private readonly AppSettings _settings;
    private readonly ResultPopupStack _popups;
    private readonly CaptureStatsService _stats;
    private readonly HistoryService _history;

    private CancellationTokenSource? _inFlightCts;

    /// <summary>当前打开的截图框选窗（用于拦重复触发，避免按多次快捷键叠出多个窗口）。</summary>
    private ScreenCaptureWindow? _captureWindow;

    /// <summary>
    /// 弹窗展开锚点（屏幕物理像素）。在「按下快捷键/鼠标键」时记录，OCR 期间鼠标移动不影响定位；
    /// 截图框选模式下改用选区右下角，让弹窗贴着框选区域朝屏幕中心展开。
    /// </summary>
    private (int X, int Y)? _anchor;

    public CaptureCoordinator(
        TextCapturePipeline pipeline,
        ImageTextService imageText,
        IQueryService query,
        ChatQueryService chat,
        AppSettings settings,
        ResultPopupStack popups,
        CaptureStatsService stats,
        HistoryService history)
    {
        _pipeline = pipeline;
        _imageText = imageText;
        _query = query;
        _chat = chat;
        _settings = settings;
        _popups = popups;
        _stats = stats;
        _history = history;
    }

    /// <summary>状态文案变化（供主窗口状态栏显示）。</summary>
    public event Action<string>? StatusChanged;

    /// <summary>
    /// 需要用户去设置页（例如首跑没配 Key）：参数是页面 key，主窗口负责把它显示出来。
    /// 用事件而不是直接持有窗口，避免取词链路反向依赖界面。
    /// </summary>
    public event Action<string>? SettingsRequested;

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

        // 首跑：没有可用的模型就先把人领到设置页。让用户选完词、截完图，最后才在弹窗里
        // 看到一句「还没有填写 API Key」，是最容易劝退的一步。
        if (!_settings.ReadyToQuery)
        {
            ShowSetupGuidance();
            return;
        }

        var ct = BeginNewRequest().Token;
        var sw = Stopwatch.StartNew();

        // 锚点取"触发那一刻"的光标位置（物理像素），后面 OCR 期间鼠标再动也不会把弹窗带偏
        _anchor = GetCursorScreenPosition();

        UiLagMonitor.Stage = "取词";
        Log.Information("—— 收到取词请求 ——");
        Log.Debug("弹窗锚点（触发时）：({X},{Y})", _anchor.Value.X, _anchor.Value.Y);

        try
        {
            string? text = null;
            var source = CaptureSource.Uia;
            // 历史记录里的来源标签（比 CaptureSource 多一个「弹窗续查」）
            var sourceLabel = "Uia";
            var captureMs = 0L;
            var lowQuality = false;

            // ① 嵌套查询：最上层弹窗里有选中文本时，直接拿它查
            var nestedSelection = _popups.TryGetSelectedText();
            if (!string.IsNullOrWhiteSpace(nestedSelection))
            {
                text = nestedSelection;
                captureMs = 0;
                sourceLabel = "Popup";
                Log.Information("从结果弹窗选区取词：{Len} 字 预览={Preview}",
                    text.Length, Preview(text));
                SetStatus("已取到弹窗里选中的内容");
            }
            else
            {
                // ② 正常取词（L1 UIA → L2 剪贴板）
                var result = await _pipeline.CaptureAsync(timeoutMs: 500, ct);
                text = result.HasText ? result.Text : null;
                source = result.Source;
                sourceLabel = result.Source.ToString();
                captureMs = result.ElapsedMs;

                Log.Information("取词结果：来源={Source} 有文本={HasText} 长度={Len} 耗时={Ms}ms",
                    source, result.HasText, text?.Length ?? 0, captureMs);

                // ③ 无选区 → 截图框选 + 识别
                if (string.IsNullOrWhiteSpace(text))
                {
                    SetStatus("未取到选区，进入截图识别…");
                    Log.Information("未取到选区，进入截图框选");

                    UiLagMonitor.Stage = "截图识别";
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

                        // Detail 里是引擎给的具体原因（例如「微信 OCR 组件缺失」），
                        // 用括号附在用户提示后面，方便用户判断是重下安装包还是换引擎。
                        var notice = string.IsNullOrWhiteSpace(ocr.Detail)
                            ? ocr.Hint
                            : $"{ocr.Hint}\n\n（{ocr.Detail}）";

                        ShowNoticePopup("截图文字识别 · 失败", notice);

                        _stats.Record(new CaptureRecord(
                            DateTime.Now, CaptureSource.Ocr, sw.ElapsedMilliseconds, false, 0, null));
                        CaptureCompleted?.Invoke();
                        return;
                    }

                    text = ocr.Text!;
                    source = CaptureSource.Ocr;
                    sourceLabel = "Ocr";
                    captureMs = sw.ElapsedMilliseconds;
                    lowQuality = ocr.LowQuality;

                    if (ocr.LowQuality)
                    {
                        SetStatus("识别结果可能不太准，正在查询…");
                        Log.Warning("截图识别质量偏低，仍继续查询");
                    }
                    else
                    {
                        SetStatus("识别完成，正在查询…");
                    }

                    Log.Information("截图识别成功：{Len} 字 低质量={Low}", text.Length, ocr.LowQuality);
                }
            }

            // ④ 新开一个弹窗做流式查询（旧弹窗保留，形成嵌套栈）
            var firstTokenMs = await QueryAndShowAsync(text, ct, lowQuality, sourceLabel: sourceLabel);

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
    /// 用给定文本在指定弹窗里重查（弹窗内编辑后重查走这条，不计入取词统计）。
    /// </summary>
    public async Task RunWithTextAsync(string text, ResultPopupWindow popup)
    {
        if (string.IsNullOrWhiteSpace(text) || popup.IsClosed)
            return;

        var ct = BeginNewRequest().Token;
        _anchor = null;

        try
        {
            await QueryAndShowAsync(text, ct, existingPopup: popup, sourceLabel: "Popup");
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

    /// <summary>
    /// 从历史记录里重新查一条：不取词，直接在鼠标旁弹一个新窗口。
    /// 走和正常查询完全相同的链路（词典优先 / 缓存 / 流式渲染）。
    /// </summary>
    public async Task RequeryAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var ct = BeginNewRequest().Token;
        _anchor = null;   // 用当前鼠标位置

        Log.Information("从历史记录重新查询：{Preview}", Preview(text));

        try
        {
            await QueryAndShowAsync(text, ct, sourceLabel: "History");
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
    private async Task<long?> QueryAndShowAsync(
        string text, CancellationToken ct, bool lowQuality = false,
        ResultPopupWindow? existingPopup = null, string sourceLabel = "",
        bool skipDictionary = false, bool recordHistory = true)
    {
        var sw = Stopwatch.StartNew();

        // 这次是谁答的、要不要跳过词库，都挂在这个上下文里传给查询链
        var context = new QueryContext { SkipDictionary = skipDictionary };

        // 前台进程名要在弹窗抢焦点之前取，否则拿到的就是自己
        var sourceApp = TextCapturePipeline.ForegroundProcessName();

        ResultPopupWindow popup;
        if (existingPopup is null || existingPopup.IsClosed)
        {
            var createSw = Stopwatch.StartNew();

            UiLagMonitor.Stage = "创建弹窗";
            popup = _popups.Create(text);
            popup.RetryRequested += retryText => _ = RunWithTextAsync(retryText, popup);
            popup.FollowUpRequested += question => _ = FollowUpAsync(popup, question);
            popup.AskAiRequested += () => _ = AskAiAsync(popup);
            popup.SettingsRequested += key => SettingsRequested?.Invoke(key);
            popup.SetQualityWarning(lowQuality, lowQuality ? OcrOutcome.LowQualityNote : null);

            var anchor = _anchor ?? GetCursorScreenPosition();
            UiLagMonitor.Stage = "弹窗显示";
            _popups.Show(popup, anchor.X, anchor.Y);
            UiLagMonitor.Stage = "等待首字";

            // 复用实例应当接近 0ms；出现「新建窗口」说明备用槽空了（嵌套查询或首次复用前）
            Log.Information("弹窗显示：{Kind}，建窗+定位+显示 {Ms}ms",
                popup.IsReused ? "复用实例" : "新建窗口", createSw.ElapsedMilliseconds);
        }
        else
        {
            popup = existingPopup;
            popup.ClearAnswer();
            popup.SetSource(text);
            popup.SetQualityWarning(lowQuality, lowQuality ? OcrOutcome.LowQualityNote : null);
        }

        long? firstTokenMs = null;
        var answer = new StringBuilder();

        // 分段/重排计数：判断「有没有流式感」就看这两个数——分段少 = 网络侧一次给完，
        // 重排少 = 渲染节流把中间态全并掉了。日志里带上才不用猜。
        var chunks = 0;
        long? lastChunkMs = null;
        var renderBase = ResultPopupWindow.PerfRenderCount;
        var dispatcher = popup.Dispatcher;

        // **在后台线程上收流**，只把「追加一段」丢回 UI 线程。
        // 为什么必须这样：SSE 一次回答能到 400 个分段，每个分段都是一次 await 续接。
        // 如果在 UI 线程上 await，这 400 次续接会挤满 Dispatcher 队列（实测每次查询卡 0.3~1.7 秒，
        // 分两次共 2 秒），低优先级的渲染计时器根本抢不到执行机会——
        // 结果就是「分段 400、重排 2」，答案近乎整块蹦出，看起来完全没有流式效果。
        await Task.Run(async () =>
        {
            await foreach (var chunk in _query.QueryStreamAsync(text, context, ct))
            {
                if (popup.IsClosed)
                {
                    Log.Information("弹窗已关闭，停止流式渲染");
                    break;
                }

                chunks++;
                var atMs = sw.ElapsedMilliseconds;

                if (firstTokenMs is null)
                {
                    firstTokenMs = atMs;
                    Log.Information("首字延迟 {Ms}ms", atMs);

                    // 来源在首段到达前就已由链路写好：同步一次标签，用户不用等答案说完
                    _ = dispatcher.BeginInvoke(DispatcherPriority.Background,
                        new Action(() => popup.SetAnswerSource(context.Source)));

                    _ = dispatcher.BeginInvoke(DispatcherPriority.Background,
                        new Action(() => SetStatus("正在生成回答…")));
                }

                lastChunkMs = atMs;
                answer.Append(chunk);

                // 一次追加只是 StringBuilder.Append + 启计时器，成本可忽略；
                // 用 Background 优先级，避免把输入/渲染顶掉。
                UiLagMonitor.Stage = "流式渲染";
                _ = dispatcher.BeginInvoke(DispatcherPriority.Background,
                    new Action(() => popup.AppendAnswer(chunk)));
            }
        });

        // 队列里可能还有没跑完的追加：先让它们落到 _answer 上，再收尾
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);

        if (!popup.IsClosed)
            popup.FinishAnswer();

        sw.Stop();
        UiLagMonitor.Stage = "空闲";
        SetStatus("回答完成");
        Log.Information("查询完成：总 {Total}ms 首字 {First}ms 末段 {Last}ms 分段 {Chunks} 重排 {Renders}",
            sw.ElapsedMilliseconds, firstTokenMs ?? 0, lastChunkMs ?? 0, chunks,
            ResultPopupWindow.PerfRenderCount - renderBase);

        // 历史：只记真正拿到内容的（取消/失败不留垃圾记录）。
        // 走后台线程，SQLite 写盘不占查询链路的收尾时间。
        if (recordHistory && answer.Length > 0 && !ct.IsCancellationRequested)
        {
            // 这一轮问答就是后续追问的上文
            popup.Conversation.Clear();
            popup.Conversation.Add(ChatTurn.User(text));
            popup.Conversation.Add(ChatTurn.Assistant(answer.ToString()));

            var snapshot = (Query: text, Answer: answer.ToString(), Source: sourceLabel, App: sourceApp);
            _ = Task.Run(() => _history.Add(snapshot.Query, snapshot.Answer, snapshot.Source, snapshot.App));
        }

        return firstTokenMs;
    }

    /// <summary>
    /// 本地词库命中的答案只有词条释义，太单薄：绕过词典让模型结合语境重答一遍。
    /// 顶栏那个按钮在词典答案上就叫「问问 AI」，和「追问」同一个位置——
    /// 答案从哪来，按钮就干哪件事，用户不用多学一个入口。
    /// </summary>
    public async Task AskAiAsync(ResultPopupWindow popup)
    {
        if (popup.IsClosed)
            return;

        var text = popup.SourceText.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
            return;

        var ct = BeginNewRequest().Token;
        _anchor = null;

        Log.Information("词条答案改为模型重答：{Preview}", Preview(text));

        try
        {
            await QueryAndShowAsync(text, ct, existingPopup: popup,
                sourceLabel: "AskAi", skipDictionary: true, recordHistory: false);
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

    /// <summary>
    /// 同窗追问：在已有弹窗里接着问，带上这一层的问答。
    ///
    /// 与「重新查询」的区别：不新建弹窗、不清空内容，把追问接在同一篇文档后面。
    /// 这也是它存在的理由——划词的下一步通常是「懂了但不确定」，一换窗口上下文就断了。
    /// </summary>
    public async Task FollowUpAsync(ResultPopupWindow popup, string question)
    {
        if (string.IsNullOrWhiteSpace(question) || popup.IsClosed)
            return;

        var ct = BeginNewRequest().Token;
        var sw = Stopwatch.StartNew();
        UiLagMonitor.Stage = "追问";

        // 快照：流式期间弹窗里的对话还会变化，边读边改会拿到半截
        var history = popup.Conversation.ToList();
        var answer = new StringBuilder();
        long? firstTokenMs = null;
        var chunks = 0;
        var dispatcher = popup.Dispatcher;

        Log.Information("追问：{Preview}（上文 {Turns} 条）", Preview(question), history.Count);

        try
        {
            await Task.Run(async () =>
            {
                await foreach (var chunk in _chat.FollowUpStreamAsync(history, question, ct))
                {
                    if (popup.IsClosed)
                    {
                        Log.Information("弹窗已关闭，停止追问");
                        break;
                    }

                    chunks++;
                    firstTokenMs ??= sw.ElapsedMilliseconds;
                    answer.Append(chunk);

                    UiLagMonitor.Stage = "流式渲染";
                    _ = dispatcher.BeginInvoke(DispatcherPriority.Background,
                        new Action(() => popup.AppendAnswer(chunk)));
                }
            });

            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);

            if (!popup.IsClosed)
                popup.FinishAnswer();

            UiLagMonitor.Stage = "空闲";
            SetStatus("回答完成");

            // 只有真拿到内容才记进对话，否则下一轮会带着一条空的 assistant 消息
            if (answer.Length > 0 && !ct.IsCancellationRequested)
            {
                popup.Conversation.Add(ChatTurn.User(question));
                popup.Conversation.Add(ChatTurn.Assistant(answer.ToString()));
            }

            Log.Information("追问完成：总 {Total}ms 首字 {First}ms 分段 {Chunks}",
                sw.ElapsedMilliseconds, firstTokenMs ?? 0, chunks);
        }
        catch (OperationCanceledException)
        {
            Log.Information("追问被取消");
            SetStatus("已取消");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "追问失败");
            SetStatus($"追问失败：{ex.Message}");

            // 追问失败只在文档末尾补一行，不盖住已经看过的那篇回答
            popup.AppendFollowUpError(ex.Message);
        }
    }

    /// <summary>首跑引导：把主窗口摆到「模型」页，而不是丢一句错误给用户。</summary>
    private void ShowSetupGuidance()
    {
        Log.Information("尚未配置可用的模型服务商，引导到模型页");
        SetStatus("先选一个模型服务商");

        SettingsRequested?.Invoke("model");

        ShowNoticePopup("还差一步：选个模型",
            "EntryLens 需要一个模型来回答问题，现在还没配。\n\n" +
            "· 不想配置：模型页选「快速试用（限时）」，直接能用。\n" +
            "· 有自己的 Key：选服务商、粘贴、点「测试」。\n" +
            "· 都没有：模型页顶部「免费额度」里挑一家去注册。");
    }

    private void ShowNoticePopup(string source, string message)
    {
        var popup = _popups.Create(source);
        popup.ShowNotice(source, message);

        var anchor = _anchor ?? GetCursorScreenPosition();
        _popups.Show(popup, anchor.X, anchor.Y);
    }

    private void ReportError(Exception ex)
    {
        Log.Error(ex, "查询流程异常");
        SetStatus($"异常：{ex.Message}");

        try
        {
            ShowNoticePopup("查询出错", $"发生异常：\n{ex.Message}");
        }
        catch (Exception popupEx)
        {
            Log.Warning(popupEx, "显示错误弹窗失败");
        }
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

    /// <summary>当前鼠标的屏幕物理坐标（WinForms 已随 WPF 一起启用，省得再写 P/Invoke）。</summary>
    private static (int X, int Y) GetCursorScreenPosition()
    {
        var position = System.Windows.Forms.Cursor.Position;
        return (position.X, position.Y);
    }

    private static string Preview(string text)
        => text.Length <= 40 ? text : text[..40] + "…";

    private static string DescribeFailure(OcrFailureReason reason) => reason switch
    {
        OcrFailureReason.NoEngine => "所选识别引擎不可用",
        OcrFailureReason.TooSmall => "框选区域太小",
        OcrFailureReason.CaptureFailed => "截图失败",
        OcrFailureReason.NoText => "未识别到文字",
        OcrFailureReason.EngineError => "识别引擎异常",
        _ => "未知原因",
    };

    /// <summary>取消在途请求、关闭所有结果弹窗（退出时调用）。</summary>
    public void Cancel()
    {
        _inFlightCts?.Cancel();
        _popups.CloseAll();
    }
}
