using System.Windows.Media.Imaging;
using Serilog;
using TermQueryTool.Services.Ocr;

namespace TermQueryTool.Services;

/// <summary>
/// 截图识别分流器：按设置决定把截图交给哪个本地引擎，或直接给视觉模型。
/// 好处是截图只做一次，多条识别路径共用同一张图（避免重复截屏、也避免两次截屏结果不一致）。
/// </summary>
public sealed class ImageTextService
{
    private readonly AppSettings _settings;
    private readonly OcrEngineRegistry _registry;
    private readonly DeepSeekQueryService _ai;

    public ImageTextService(AppSettings settings, OcrEngineRegistry registry, DeepSeekQueryService ai)
    {
        _settings = settings;
        _registry = registry;
        _ai = ai;
    }

    /// <summary>识别屏幕区域文字。永远返回结果对象（成功/失败都带原因）。</summary>
    public async Task<OcrOutcome> RecognizeAsync(ScreenRegion region, CancellationToken ct = default)
    {
        if (region.Width < 12 || region.Height < 12)
            return new OcrOutcome(null, OcrFailureReason.TooSmall);

        BitmapSource bitmap;
        try
        {
            // 截屏是 GDI+ 同步调用，放后台线程，避免识别时 UI 卡一下
            bitmap = await Task.Run(() => ScreenCapture.CaptureRegion(region), ct);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "截图失败：({L},{T})-({R},{B}) {W}x{H}",
                region.Left, region.Top, region.Right, region.Bottom,
                region.Width, region.Height);
            return new OcrOutcome(null, OcrFailureReason.CaptureFailed, ex.Message);
        }

        Log.Information("截图成功 {W}x{H}，识别方式={Mode}",
            bitmap.PixelWidth, bitmap.PixelHeight, _settings.ImageRecognition);

        return _settings.ImageRecognition switch
        {
            ImageRecognitionMode.VisionModel =>
                await RecognizeByVisionAsync(bitmap, ct),

            ImageRecognitionMode.WeChatOcr =>
                await RunLocalAsync("wechat", bitmap, ct),

            ImageRecognitionMode.RapidOcr =>
                await RunLocalAsync("rapid", bitmap, ct),

            // 本地引擎优先（微信 → RapidOCR → 系统），失败再交给视觉模型
            ImageRecognitionMode.SystemOcrThenVision =>
                await LocalThenVisionAsync(bitmap, ct),

            _ => await RunLocalAsync("system", bitmap, ct),
        };
    }

    /// <summary>
    /// 跑指定的本地引擎。引擎不可用（模型缺失、目录被删）时降级到系统 OCR，
    /// 保证「设置里选的引擎临时坏掉」不会让划词直接没反应。
    /// </summary>
    private async Task<OcrOutcome> RunLocalAsync(string id, BitmapSource bitmap, CancellationToken ct)
    {
        var engine = _registry.Find(id);
        if (engine is null)
            return new OcrOutcome(null, OcrFailureReason.NoEngine, $"未知的识别引擎：{id}");

        if (!engine.IsAvailable)
        {
            Log.Warning("引擎「{Engine}」不可用（{Status}），降级到系统 OCR", id, engine.StatusText);

            var fallback = _registry.Find("system");
            if (fallback is null || !fallback.IsAvailable)
                return new OcrOutcome(null, OcrFailureReason.NoEngine, engine.StatusText);

            var fallbackOutcome = await fallback.RecognizeAsync(bitmap, ct);
            if (fallbackOutcome.Success)
                return fallbackOutcome;

            return new OcrOutcome(fallbackOutcome.Text, fallbackOutcome.Reason,
                $"{engine.StatusText}；备用引擎也失败：{fallbackOutcome.Detail}");
        }

        return await engine.RecognizeAsync(bitmap, ct);
    }

    /// <summary>本地引擎优先，拿不到文字再交给视觉模型。</summary>
    private async Task<OcrOutcome> LocalThenVisionAsync(BitmapSource bitmap, CancellationToken ct)
    {
        var engine = _registry.PickPreferredLocal();
        if (engine is null)
        {
            Log.Warning("没有可用的本地 OCR 引擎，直接走视觉模型");
            return await RecognizeByVisionAsync(bitmap, ct);
        }

        var outcome = await engine.RecognizeAsync(bitmap, ct);
        if (outcome.Success)
            return outcome;

        Log.Information("本地引擎「{Engine}」未成功（{Reason}），转视觉模型兜底", engine.Id, outcome.Reason);

        var vision = await RecognizeByVisionAsync(bitmap, ct);

        // 视觉模型也失败时，返回更能指导用户的那个原因
        return vision.Success ? vision : outcome;
    }

    private async Task<OcrOutcome> RecognizeByVisionAsync(BitmapSource bitmap, CancellationToken ct)
    {
        // 没有 Key 时不要抛异常到界面上，转成带指引的失败
        if (string.IsNullOrWhiteSpace(_settings.EffectiveApiKey))
        {
            Log.Warning("选择视觉模型识别，但没有配置 API Key");
            return new OcrOutcome(null, OcrFailureReason.EngineError,
                "未配置 API Key，无法调用视觉模型。请到「设置」填写 API Key，或把识别方式改为本地 OCR 引擎。");
        }

        try
        {
            var png = await Task.Run(() => ScreenOcrService.ToPngBytes(bitmap), ct);
            var text = await _ai.RecognizeImageTextAsync(png, ct);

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
            Log.Error(ex, "视觉模型识别失败");
            return new OcrOutcome(null, OcrFailureReason.EngineError, ex.Message);
        }
    }
}
