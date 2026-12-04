using System.IO;
using System.Windows.Media.Imaging;

namespace EntryLens.Services.Ocr;

/// <summary>OCR 失败原因，用于给用户可操作的提示。</summary>
public enum OcrFailureReason
{
    None = 0,

    /// <summary>没有任何可用的识别引擎（组件缺失）。</summary>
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

/// <summary>
/// OCR 结果：成功带文本，失败带原因与「面向用户」的可读提示。
/// 提示文案只讲用户该怎么做，不暴露内部目录/文件名这类只在开发机上有意义的信息。
/// </summary>
/// <param name="LowQuality">识别结果可能不准（小字/深色主题），仍返回文本但界面可提醒。</param>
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
            "截图里的文字没能识别出来。\n\n" +
            "请到「设置 → 图片识别」确认当前引擎可用；如果一直不行，重新下载一次完整安装包最省事。",
        OcrFailureReason.TooSmall =>
            "框选区域太小，无法识别。\n\n请重新框选，把文字完整框进来、框大一些。",
        OcrFailureReason.CaptureFailed =>
            "截图失败，可能被安全软件拦截，或目标窗口用了硬件加速（如视频/游戏窗口）。\n\n请重试一次，或换个普通窗口再截。",
        OcrFailureReason.NoText =>
            "没有识别到文字。\n\n" +
            "可能是区域里没有文字、文字太模糊或字号太小。请放大画面后重新框选。",
        OcrFailureReason.EngineError =>
            $"识别时出了点问题：{Detail ?? "未知错误"}\n\n" +
            "请重试一次；若一直失败，可到「设置 → 图片识别」换一个识别方式。",
        _ => string.Empty,
    };

    /// <summary>识别质量偏低时给用户的说明（成功但有风险）。</summary>
    public const string LowQualityNote =
        "识别结果可能有误（小字或深色背景容易这样）。如果答案不对，请放大后重新框选。";
}

/// <summary>OCR 公用的图片编码工具。</summary>
public static class OcrImageUtil
{
    /// <summary>BitmapSource → PNG 字节（各识别引擎都吃 PNG）。</summary>
    public static byte[] ToPngBytes(BitmapSource source)
    {
        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(ms);
        return ms.ToArray();
    }
}
