using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using Serilog;
using WeChatOcr;

namespace TermQueryTool.Services.Ocr;

/// <summary>
/// 微信 OCR：和微信客户端「截图识字」同一个引擎（WeChatOCR.exe + mmmojo 管道）。
/// 完全离线、不需要安装微信，识别质量对中文/中英混排/小字号明显优于系统 OCR。
///
/// 注意：引擎本体是腾讯客户端里提取出来的二进制，随程序分发前请自行评估授权，
/// 个人自用没问题，对外商业化发布建议换成 <see cref="RapidOcrRecognizer"/>。
/// </summary>
public sealed class WeChatOcrRecognizer : ITextRecognizer, IDisposable
{
    /// <summary>引擎冷启动要拉子进程，给足超时；正常识别通常 100~300ms。</summary>
    private static readonly TimeSpan TaskTimeout = TimeSpan.FromSeconds(15);

    /// <summary>微信引擎是单实例串行的，用信号量排队，避免并发把任务 id 搅乱。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    private ImageOcr? _engine;
    private bool _disposed;

    public string Id => "wechat";

    public string DisplayName => "微信 OCR";

    /// <summary>引擎数据目录（WeChatOCR.exe 与模型都在这）。</summary>
    public static string DataDirectory => Path.Combine(AppContext.BaseDirectory, "wco_data");

    private static string EngineExePath => Path.Combine(DataDirectory, "WeChatOCR.exe");

    public bool IsAvailable =>
        Directory.Exists(DataDirectory)
        && File.Exists(EngineExePath)
        && File.Exists(Path.Combine(DataDirectory, "Model", "OCRRecogFP32V1.1.0.26.xnet"));

    public string StatusText
    {
        get
        {
            if (IsAvailable)
                return "微信 OCR：可用（与微信「截图识字」同款引擎，离线、免安装微信）";

            if (!Directory.Exists(DataDirectory))
                return $"微信 OCR：不可用（缺少目录 {DataDirectory}）";

            return "微信 OCR：不可用（wco_data 不完整，缺少 WeChatOCR.exe 或模型文件）";
        }
    }

    public async Task<OcrOutcome> RecognizeAsync(BitmapSource bitmap, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return new OcrOutcome(null, OcrFailureReason.NoEngine, "微信 OCR 运行时目录不完整");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var completion = new TaskCompletionSource<WeChatOcrResult?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            // 首次 EnsureEngine 会拉起 WeChatOCR.exe 子进程、PNG 编码也是同步重活，
            // 统一丢线程池，避免识别期间卡 UI（引擎创建在 _gate 内串行，无并发问题）。
            _ = Task.Run(() =>
            {
                try
                {
                    var engine = EnsureEngine();
                    var png = ScreenOcrService.ToPngBytes(bitmap);
                    if (png.Length == 0)
                    {
                        completion.TrySetException(new InvalidOperationException("图片编码结果为空"));
                        return;
                    }

                    engine.Run(png, (_, result) => completion.TrySetResult(result));
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }, CancellationToken.None);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TaskTimeout);

            WeChatOcrResult? result;
            try
            {
                result = await completion.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Log.Warning("微信 OCR {Sec} 秒内未返回结果", TaskTimeout.TotalSeconds);
                return new OcrOutcome(null, OcrFailureReason.EngineError,
                    $"微信 OCR 在 {TaskTimeout.TotalSeconds:F0} 秒内没有返回结果，" +
                    "引擎可能被杀毒软件拦截，可到「设置」改用系统 OCR 或 RapidOCR。");
            }

            var text = ExtractText(result);
            Log.Information("微信 OCR 完成：{Len} 字，块数={Count}",
                text.Length, result?.OcrResult?.SingleResult?.Count ?? 0);

            if (string.IsNullOrWhiteSpace(text))
                return new OcrOutcome(null, OcrFailureReason.NoText);

            return new OcrOutcome(text, OcrFailureReason.None);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "微信 OCR 识别异常");
            return new OcrOutcome(null, OcrFailureReason.EngineError, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private ImageOcr EnsureEngine()
    {
        if (_engine is not null)
            return _engine;

        // 引擎按 <baseDir>/wco_data 找数据，必须显式指到 exe 所在目录（默认是当前工作目录）
        DataLocation.SetBaseDirectory(AppContext.BaseDirectory);
        _engine = new ImageOcr();
        Log.Information("微信 OCR 引擎已启动，数据目录={Dir}", DataDirectory);
        return _engine;
    }

    /// <summary>
    /// 把引擎返回的块拼成纯文本。
    /// 保持引擎给的阅读顺序：SingleResult 本身就是按行/块排好的，
    /// 再按坐标排序反而会把同一行的碎片打散。
    /// </summary>
    private static string ExtractText(WeChatOcrResult? result)
    {
        var blocks = result?.OcrResult?.SingleResult;
        if (blocks is null || blocks.Count == 0)
            return "";

        var sb = new StringBuilder();
        foreach (var block in blocks)
        {
            var line = block.SingleStrUtf8?.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            if (sb.Length > 0)
                sb.Append('\n');
            sb.Append(line);
        }

        return sb.ToString().Trim();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        try
        {
            _engine?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "释放微信 OCR 引擎失败（可忽略）");
        }
        finally
        {
            _engine = null;
            _gate.Dispose();
        }
    }
}
