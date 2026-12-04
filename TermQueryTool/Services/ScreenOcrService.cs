using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Serilog;
using TermQueryTool.Services.Ocr;
using Windows.Globalization;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using WinBitmapDecoder = Windows.Graphics.Imaging.BitmapDecoder;
using WinBitmapPixelFormat = Windows.Graphics.Imaging.BitmapPixelFormat;
using WinBitmapAlphaMode = Windows.Graphics.Imaging.BitmapAlphaMode;
using WinSoftwareBitmap = Windows.Graphics.Imaging.SoftwareBitmap;

namespace TermQueryTool.Services;

/// <summary>OCR 失败原因，用于给用户可操作的提示。</summary>
public enum OcrFailureReason
{
    None = 0,
    /// <summary>系统没有任何可用 OCR 引擎/语言包。</summary>
    NoEngine,
    /// <summary>框选区域过小。</summary>
    TooSmall,
    /// <summary>截屏失败（GDI 返回空或被拦截）。</summary>
    CaptureFailed,
    /// <summary>识别完成但没有文字。</summary>
    NoText,
    /// <summary>识别过程抛异常。</summary>
    EngineError,
}

/// <summary>OCR 结果：成功带文本，失败带原因与可读提示。</summary>
/// <param name="LowQuality">
/// 识别出来的文字"形似但可能乱"（典型：深色主题小字、抗锯齿文字）。
/// 仍然返回文本供查询，但界面应提示用户结果可能不准。
/// </param>
public sealed record OcrOutcome(
    string? Text,
    OcrFailureReason Reason,
    string? Detail = null,
    bool LowQuality = false)
{
    public bool Success => Reason == OcrFailureReason.None && !string.IsNullOrWhiteSpace(Text);

    /// <summary>给用户看的提示文案（可直接显示在弹窗里）。</summary>
    public string Hint => Reason switch
    {
        OcrFailureReason.NoEngine =>
            "当前选择的本地文字识别引擎不可用。\n\n" +
            "打开「设置 → 图片识别」，下方的引擎状态会写明缺什么（微信 OCR 缺 wco_data 目录、RapidOCR 缺模型文件、系统 OCR 缺中文语言包）。\n" +
            "切到一个状态为「可用」的引擎即可；也可以改成「视觉模型」跳过本地识别。",
        OcrFailureReason.TooSmall =>
            "框选区域太小，无法识别。\n\n请重新框选，尽量把文字框完整、框大一些。",
        OcrFailureReason.CaptureFailed =>
            "截图失败，可能被安全软件拦截，或目标窗口使用了硬件加速（如部分视频/游戏窗口）。\n\n" +
            "可以试着先给该窗口截个图（PrintScreen）再重试。",
        OcrFailureReason.NoText =>
            "没有识别到文字。\n\n" +
            "可能原因：区域里没有文字、文字过于模糊、字号太小，或是纯图标/图形。\n" +
            "请放大画面后重新框选；也可以到「设置」把图片识别改成「视觉模型」再试。",
        OcrFailureReason.EngineError =>
            $"识别过程出错：{Detail ?? "未知错误"}\n\n请重试；若持续失败，可在「设置 → 图片识别」换一个引擎（微信 OCR / RapidOCR / 系统 OCR / 视觉模型）。",
        _ => string.Empty,
    };

    /// <summary>识别质量偏低时给用户的说明（成功但有风险）。</summary>
    public const string LowQualityNote =
        "识别结果可能是乱码（深色主题或小字号容易这样）。" +
        "若答案不对，请放大后重新框选，或到「设置」把图片识别改成「视觉模型」。";
}

/// <summary>
/// 系统内建 OCR：Windows.Media.Ocr（免分发，项目书选型）。
/// 离线、免密钥、速度快；缺点是只出文字，表格结构和公式会乱。
/// </summary>
public sealed class ScreenOcrService : ITextRecognizer
{
    private OcrEngine? _engine;
    private bool _engineProbed;

    /// <summary>当前引擎识别语言，供日志与设置页展示。</summary>
    public string? EngineLanguage { get; private set; }

    // ===== ITextRecognizer =====

    public string Id => "system";

    public string DisplayName => "系统 OCR";

    /// <summary>可用性探测有副作用（创建引擎），只做一次并缓存结果。</summary>
    public bool IsAvailable
    {
        get
        {
            EnsureProbed();
            return _engine is not null;
        }
    }

    public string StatusText => DescribeAvailability();

    public Task<OcrOutcome> RecognizeAsync(BitmapSource bitmap, CancellationToken ct = default)
        => RecognizeBitmapAsync(bitmap, ct);

    private void EnsureProbed()
    {
        if (_engineProbed)
            return;

        _engine = TryCreateEngine();
        _engineProbed = true;
    }

    /// <summary>
    /// 探测系统 OCR 可用性（设置页展示用）：能拿到引擎返回语言描述，否则说明缺语言包。
    /// </summary>
    public string DescribeAvailability()
    {
        EnsureProbed();

        if (_engine is not null)
            return $"系统 OCR：可用（识别语言 {EngineLanguage ?? "未知"}）";

        var available = OcrEngine.AvailableRecognizerLanguages
            .Select(l => l.LanguageTag)
            .ToList();

        return available.Count == 0
            ? "系统 OCR：不可用（未安装任何 OCR 语言包，请用「视觉模型」或到 Windows 设置安装语言包）"
            : $"系统 OCR：可用语言有限（{string.Join("、", available)}），中文可能识别不佳";
    }

    /// <summary>
    /// 识别一个已有位图（截图只做一次，系统 OCR 与视觉模型共用同一张图）。
    /// </summary>
    public async Task<OcrOutcome> RecognizeBitmapAsync(BitmapSource bitmap, CancellationToken ct = default)
    {
        if (bitmap is null || bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
            return new OcrOutcome(null, OcrFailureReason.CaptureFailed, "位图为空");

        if (!_engineProbed)
        {
            _engine = TryCreateEngine();
            _engineProbed = true;

            if (_engine is null)
                Log.Warning("系统没有可用的 OCR 引擎（未安装任何 OCR 语言包）");
            else
                Log.Information("系统 OCR 引擎就绪，语言={Lang}", EngineLanguage);
        }

        if (_engine is null)
            return new OcrOutcome(null, OcrFailureReason.NoEngine);

        try
        {
            // 预处理（反色/放大，逐像素）与 PNG 编码都是 CPU 活，放线程池避免卡 UI
            var prepared = await Task.Run(() => PreprocessForOcr(bitmap, ct), ct);
            var softwareBitmap = await ToSoftwareBitmapAsync(prepared, ct);
            var result = await _engine.RecognizeAsync(softwareBitmap);
            var text = result.Text?.Trim();

            Log.Information("系统 OCR 完成：{Len} 字（原图 {OW}x{OH} → 预处理 {PW}x{PH}）",
                text?.Length ?? 0,
                bitmap.PixelWidth, bitmap.PixelHeight,
                prepared.PixelWidth, prepared.PixelHeight);

            if (string.IsNullOrWhiteSpace(text))
                return new OcrOutcome(null, OcrFailureReason.NoText);

            var lowQuality = LooksLikeGarbage(text);
            if (lowQuality)
            {
                Log.Warning("识别文本疑似乱码，预览：{Preview}",
                    text.Length <= 60 ? text : text[..60] + "…");
            }

            return new OcrOutcome(text, OcrFailureReason.None, null, lowQuality);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "系统 OCR 识别异常");
            return new OcrOutcome(null, OcrFailureReason.EngineError, ex.Message);
        }
    }

    /// <summary>
    /// 依次尝试：中文 → 用户语言 → 任一可用语言。
    /// </summary>
    private OcrEngine? TryCreateEngine()
    {
        var engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans-CN"));
        if (engine is not null)
        {
            EngineLanguage = engine.RecognizerLanguage?.LanguageTag ?? "zh-Hans-CN";
            return engine;
        }

        engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is not null)
        {
            EngineLanguage = engine.RecognizerLanguage?.LanguageTag ?? "(用户语言)";
            return engine;
        }

        foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
        {
            engine = OcrEngine.TryCreateFromLanguage(lang);
            if (engine is not null)
            {
                EngineLanguage = lang.LanguageTag;
                return engine;
            }
        }

        return null;
    }

    /// <summary>
    /// OCR 前的图像预处理，两件事：
    /// 1) 深色背景反色——系统 OCR 对「白底黑字」识别率明显高于「黑底白字」；
    /// 2) 小图放大 2 倍——系统 OCR 对小字号（12px 以下）识别率很差，放大后提升明显。
    /// 代价是一次像素遍历，几十毫秒级，划词场景可接受。
    /// </summary>
    private static BitmapSource PreprocessForOcr(BitmapSource source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 统一转 Bgra32，方便逐像素处理
        BitmapSource src = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int width = src.PixelWidth;
        int height = src.PixelHeight;
        int stride = width * 4;

        var pixels = new byte[stride * height];
        src.CopyPixels(pixels, stride, 0);

        // 采样估算平均亮度（不遍历全图像素，大图也快）
        long sum = 0;
        int count = 0;
        int step = Math.Max(4, (width * height / 20000) * 4);

        for (int i = 0; i + 2 < pixels.Length; i += step)
        {
            // Bgra32：B=pixels[i], G=pixels[i+1], R=pixels[i+2]
            sum += (pixels[i] * 114 + pixels[i + 1] * 587 + pixels[i + 2] * 299) / 1000;
            count++;
        }

        int avgLuma = count == 0 ? 255 : (int)(sum / count);

        // 偏暗 → 反色成白底黑字
        if (avgLuma < 110)
        {
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                pixels[i] = (byte)(255 - pixels[i]);
                pixels[i + 1] = (byte)(255 - pixels[i + 1]);
                pixels[i + 2] = (byte)(255 - pixels[i + 2]);
            }

            Log.Debug("OCR 预处理：反色（平均亮度 {Luma}）", avgLuma);
        }

        var normalized = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        normalized.Freeze();

        // 小图放大 2 倍：系统 OCR 对 12~14px 的文字识别率很差，放大后提升明显。
        // 上限同时受 OCR 引擎最大尺寸与内存约束（放大后像素数翻 4 倍）。
        var maxDim = (int)OcrEngine.MaxImageDimension;
        if (width <= 1600 && height <= 1600 &&
            width * 2 <= maxDim && height * 2 <= maxDim &&
            (long)width * height * 4 <= 80L * 1024 * 1024)
        {
            var scaled = new TransformedBitmap(normalized, new ScaleTransform(2, 2));
            scaled.Freeze();
            Log.Debug("OCR 预处理：放大 2 倍");
            return scaled;
        }

        return normalized;
    }

    /// <summary>
    /// 启发式判断识别结果是否"形似但乱"。
    /// 典型乱码特征：结果被切成大量单字 token（中文逐字识别失败时最明显）。
    /// 只用于提示用户，不会丢弃文本。
    /// </summary>
    private static bool LooksLikeGarbage(string text)
    {
        var tokens = text.Split(
            new[] { ' ', '\t', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries);

        if (tokens.Length < 12)
            return false;   // 样本太少不下结论

        var singleChar = tokens.Count(t => t.Length == 1);
        return singleChar / (double)tokens.Length > 0.65;
    }

    /// <summary>
    /// BitmapSource → SoftwareBitmap：经 PNG 编码/解码绕行，简单可靠。
    /// </summary>
    internal static async Task<WinSoftwareBitmap> ToSoftwareBitmapAsync(
        BitmapSource source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var pngBytes = await Task.Run(() => ToPngBytes(source), ct);

        using var memStream = new InMemoryRandomAccessStream();
        await memStream.WriteAsync(pngBytes.AsBuffer());
        memStream.Seek(0);

        var decoder = await WinBitmapDecoder.CreateAsync(memStream);
        return await decoder.GetSoftwareBitmapAsync(
            WinBitmapPixelFormat.Bgra8, WinBitmapAlphaMode.Premultiplied);
    }

    /// <summary>BitmapSource → PNG 字节（视觉模型上传用）。</summary>
    public static byte[] ToPngBytes(BitmapSource source)
    {
        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(ms);
        return ms.ToArray();
    }
}
