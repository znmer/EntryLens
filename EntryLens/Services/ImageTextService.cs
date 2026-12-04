using System.Windows.Media.Imaging;
using Serilog;
using EntryLens.Services.Ocr;

namespace EntryLens.Services;

/// <summary>
/// 截图识别分流器：截图只截一次，再交给设置里选定的本地引擎（微信 OCR / RapidOCR）。
/// 选定引擎不可用时自动换成另一个可用引擎，避免「引擎临时坏掉」让划词直接没反应。
/// </summary>
public sealed class ImageTextService
{
    private readonly AppSettings _settings;
    private readonly OcrEngineRegistry _registry;

    public ImageTextService(AppSettings settings, OcrEngineRegistry registry)
    {
        _settings = settings;
        _registry = registry;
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
            return new OcrOutcome(null, OcrFailureReason.CaptureFailed);
        }

        Log.Information("截图成功 {W}x{H}，识别方式={Mode}",
            bitmap.PixelWidth, bitmap.PixelHeight, _settings.ImageRecognition);

        var engineId = _settings.ImageRecognition == ImageRecognitionMode.RapidOcr
            ? "rapid"
            : "wechat";

        var engine = _registry.Find(engineId);
        if (engine is null || !engine.IsAvailable)
        {
            var fallback = _registry.PickAvailable(exceptId: engineId);
            if (fallback is null)
            {
                Log.Warning("识别引擎不可用，且没有备选引擎：{Status}",
                    engine?.StatusText ?? $"未知引擎 {engineId}");
                return new OcrOutcome(null, OcrFailureReason.NoEngine);
            }

            Log.Warning("识别引擎「{Id}」不可用，自动改用「{Fallback}」", engineId, fallback.DisplayName);
            engine = fallback;
        }

        return await engine.RecognizeAsync(bitmap, ct);
    }
}
