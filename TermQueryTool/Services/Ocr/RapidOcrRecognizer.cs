using System.IO;
using System.Windows.Media.Imaging;
using RapidOcrNet;
using Serilog;
using SkiaSharp;

namespace TermQueryTool.Services.Ocr;

/// <summary>
/// RapidOCR：PaddleOCR 的 ONNX 推理落地版（Apache-2.0，可自由分发）。
/// 检测/分类模型用 NuGet 自带的 PP-OCRv5，识别模型换成中文 PP-OCRv4 —— 包里只带拉丁模型。
/// 纯进程内推理，没有子进程，不会被杀软拦。
/// </summary>
public sealed class RapidOcrRecognizer : ITextRecognizer, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RapidOcr? _engine;
    private bool _disposed;

    public string Id => "rapid";

    public string DisplayName => "RapidOCR";

    private static string ModelsV5 => Path.Combine(AppContext.BaseDirectory, "models", "v5");
    private static string ModelsZh => Path.Combine(AppContext.BaseDirectory, "models", "zh");

    private static string DetPath => Path.Combine(ModelsV5, RapidOcr.DefaultDetModelPath);
    private static string ClsPath => Path.Combine(ModelsV5, RapidOcr.DefaultClsModelPath);
    private static string RecPath => Path.Combine(ModelsZh, "ch_PP-OCRv4_rec_infer.onnx");
    private static string KeysPath => Path.Combine(ModelsZh, "ppocr_keys_v1.txt");

    public bool IsAvailable
        => File.Exists(DetPath) && File.Exists(ClsPath)
           && File.Exists(RecPath) && File.Exists(KeysPath);

    public string StatusText
    {
        get
        {
            if (IsAvailable)
                return "RapidOCR：可用（PaddleOCR ONNX 本地推理，开源可分发）";

            var missing = new List<string>();
            if (!File.Exists(DetPath)) missing.Add("检测模型");
            if (!File.Exists(ClsPath)) missing.Add("方向分类模型");
            if (!File.Exists(RecPath)) missing.Add("中文识别模型");
            if (!File.Exists(KeysPath)) missing.Add("中文字典");

            return $"RapidOCR：不可用（缺少 {string.Join("、", missing)}，应位于 {Path.Combine(AppContext.BaseDirectory, "models")}）";
        }
    }

    public async Task<OcrOutcome> RecognizeAsync(BitmapSource bitmap, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return new OcrOutcome(null, OcrFailureReason.NoEngine, "RapidOCR 模型文件不完整");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // OCR 全程 CPU 密集（含 PNG 编码 + 模型加载），一律放线程池，避免卡 UI
            return await Task.Run(() =>
            {
                var png = ScreenOcrService.ToPngBytes(bitmap);
                if (png.Length == 0)
                    return new OcrOutcome(null, OcrFailureReason.CaptureFailed, "图片编码结果为空");

                var engine = EnsureEngine();

                using var skBitmap = SKBitmap.Decode(png);
                if (skBitmap is null)
                    return new OcrOutcome(null, OcrFailureReason.CaptureFailed, "图片解码失败");

                var result = engine.Detect(skBitmap, RapidOcrOptions.Default);
                var text = result.StrRes?.Trim() ?? "";

                Log.Information("RapidOCR 完成：{Len} 字，{Blocks} 行", text.Length, result.TextBlocks.Length);

                return string.IsNullOrWhiteSpace(text)
                    ? new OcrOutcome(null, OcrFailureReason.NoText)
                    : new OcrOutcome(text, OcrFailureReason.None);
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "RapidOCR 识别异常");
            return new OcrOutcome(null, OcrFailureReason.EngineError, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private RapidOcr EnsureEngine()
    {
        if (_engine is not null)
            return _engine;

        var engine = new RapidOcr();
        engine.InitModels(DetPath, ClsPath, RecPath, KeysPath);
        _engine = engine;

        Log.Information("RapidOCR 模型已加载：det={Det} rec={Rec}", DetPath, RecPath);
        return engine;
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
            Log.Debug(ex, "释放 RapidOCR 引擎失败（可忽略）");
        }
        finally
        {
            _engine = null;
            _gate.Dispose();
        }
    }
}
